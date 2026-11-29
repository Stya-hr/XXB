using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using XXB.Core.Abstractions;
using XXB.Core.CreatureOcr;
using XXB.Core.Fishing;
using XXB.Core.Runtime;
using XXB.Windows.Capture;
using XXB.Windows.Ocr;
using XXB.Windows.Storage;
using XXB.Desktop.Themes;

namespace XXB.Desktop.Session;

internal sealed partial class WorkingSession : IWorkbenchSession, IDisposable
{
    private static readonly WindowTarget Default = new("default", "默认游戏窗口");
    private static readonly WindowRegion DefaultOcrRegion = new(115, 606, 114, 36);
    private const string SettingsFile = "config/settings.json";
    private const string CountsFile = "stats/creatures.json";
    private const string CatalogFile = "config/creature-catalog.json";
    private readonly PrintWindowCapture windows = new();
    private readonly SharedCapture capture;
    private readonly PortableStore store;
    private readonly DispatcherTimer timer;
    private readonly object logsLock = new();
    private readonly object logWriteLock = new();
    private readonly List<LogEntry> logs = [];
    private readonly Dictionary<WindowTarget, WindowIdentity> identities = [];
    private readonly Dictionary<ModuleId, CancellationTokenSource> running = [];
    private readonly Dictionary<ModuleId, string> phases = [];
    private Settings settings = Settings.Default;
    private Dictionary<string, int> totals = [];
    private IReadOnlyList<FishingTemplateEntry> templates = [];
    private Dictionary<string, int> sessionCounts = [];
    private string? captureIssue;
    private bool logWriteFailed;
    private bool disposed;
    private long logSequence;

    public WorkingSession(PortableStore? storage = null)
    {
        store = storage ?? PortableStore.ForApplication();
        capture = new SharedCapture(windows);
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) =>
        {
            capture.CaptureNext();
            MonitorCapture();
        };
        try
        {
            var document = store.Read<JsonElement>(SettingsFile);
            settings = document.ValueKind == JsonValueKind.Object ? document.Deserialize<Settings>() ?? Settings.Default : Settings.Default;
            var migrateSettings = false;
            var fishing = document.ValueKind == JsonValueKind.Object && document.TryGetProperty("Fishing", out var values) &&
                values.ValueKind == JsonValueKind.Object
                ? FishingRegionMigration.Restore(settings.Fishing ?? new(), values, out migrateSettings)
                : settings.Fishing;
            settings = settings with
            {
                Region = (settings.Region ?? DefaultOcrRegion).Normalize(),
                Fish = settings.Fish ?? Settings.Default.Fish,
                Line = settings.Line ?? Settings.Default.Line,
                Fishing = fishing,
                LogRetentionDays = Math.Clamp(settings.LogRetentionDays, 1, 3650)
            };
            totals = settings.CreatureTotals ?? store.Read<Dictionary<string, int>>(CountsFile) ?? [];
            InitializeFishingTemplates(migrateSettings, firstRun: document.ValueKind == JsonValueKind.Undefined);
        }
        catch (Exception error) when (IsConfigurationError(error))
        {
            Log(LogLevel.Error, "数据", error.Message);
        }
        CleanupLogsIfNeeded();
        RefreshTargets();
        LoadPreviewPreferences();
        Log(LogLevel.Normal, "运行", "工作台已就绪");
    }

    public event EventHandler? Changed;
    public event Action<LogEntry>? LogAdded;
    public IReadOnlyList<WindowTarget> Targets { get; private set; } = [];
    public WindowTarget Target { get; private set; } = Default;
    public bool SafeMode => settings.SafeMode;
    public bool RunAsAdministrator => settings.RunAsAdministrator;
    public string ThemeModeKey => ThemeManager.GetKey(settings.ThemeModeKey);
    public string AccentThemeKey => AccentThemeManager.Get(settings.AccentThemeKey).Key;
    public bool HasCatalogEditor => true;
    public bool SupportsCalibration => true;
    public bool BackgroundReel => settings.BackgroundReel;
    public PatrolMethod PatrolMethod => (settings.Fishing ?? new()).PatrolMethod;
    public FishingOptions FishingOptions => settings.Fishing ?? new();
    public IReadOnlyList<string> FishingTemplates { get; private set; } = [];
    public string? SelectedFishingTemplate => settings.SelectedFishingTemplate;
    public bool PreviewVisible { get; private set; }
    public IReadOnlyList<LogEntry> Logs
    {
        get
        {
            lock (logsLock)
                return logs.ToArray();
        }
    }
    public IReadOnlyList<RecognitionCountGroup> RecognitionGroups { get; private set; } = [];
    public CapturedFrame? PreviewFrame => PreviewVisible ? capture.Latest.Frame : null;
    public FishingPreviewFrame? FishingPreview { get; private set; }
    public PreviewPreferences PreviewPreferences { get; private set; } = new();
    public string PreviewStatus => PreviewVisible ? capture.Latest.Reason ?? "等待截图" : "预览已关闭";
    public string DataDirectory => store.DataDirectory;
    public string LogDirectory => store.LogDirectory;
    public bool LogCleanupEnabled => settings.LogCleanupEnabled;
    public int LogRetentionDays => settings.LogRetentionDays;
    public WindowRegion Region => settings.Region ?? DefaultOcrRegion;
    private WindowIdentity TargetIdentity => settings.Target ?? PrintWindowCapture.DefaultTarget;

    public ModuleState GetModule(ModuleId module) => new(module, running.ContainsKey(module), phases.GetValueOrDefault(module, "待启动"));

    public InferenceOptions GetInference(InferenceTask task) => task == InferenceTask.Detection ? settings.Fish : settings.Line;

    public void SetInference(InferenceTask task, InferenceOptions options)
    {
        if (CalibrationRunning || options == GetInference(task))
            return;
        settings = task == InferenceTask.Detection ? settings with { Fish = options } : settings with { Line = options };
        SaveSettings();
    }

    public void SetRegion(WindowRegion region)
    {
        var normalized = region.Normalize();
        if (!this.CanEditRegion(RecognitionRegion.Ocr) || Region == normalized)
            return;
        settings = settings with { Region = normalized };
        SaveSettings();
    }

    public bool IsRegionFrameCurrent(CapturedFrame frame) => PrintWindowCapture.MatchesClient(frame);

    public string? ApplyRegion(RecognitionRegion kind, WindowRegion region)
    {
        if (!this.CanEditRegion(kind))
            return "请先停止相关模块";
        if (region != region.Normalize())
            return "识别区域超出窗口范围";
        if (this.ReadRegion(kind) == region)
            return null;

        var candidate = kind == RecognitionRegion.Ocr
            ? settings with { Region = region }
            : settings with { Fishing = FishingOptions.WithRegion(kind, region) };
        try
        {
            store.Write(SettingsFile, candidate);
        }
        catch (Exception error) when (IsConfigurationError(error))
        {
            Log(LogLevel.Error, "预览", error.Message);
            return "保存识别区域失败，请重试";
        }

        settings = candidate;
        Notify();
        return null;
    }

    public void SetSafeMode(bool enabled)
    {
        if (SafeMode == enabled)
            return;
        settings = settings with { SafeMode = enabled };
        if (enabled)
        {
            SetCalibration(false);
            ReleaseFishingInput();
        }
        SaveSettings();
        Log(LogLevel.Normal, "调试", enabled ? "已开启安全模式" : "已关闭安全模式");
    }

    public void SetRunAsAdministrator(bool enabled)
    {
        if (RunAsAdministrator == enabled)
            return;
        settings = settings with { RunAsAdministrator = enabled };
        SaveSettings();
        Log(LogLevel.Normal, "设置", enabled ? "已开启管理员启动" : "已关闭管理员启动");
    }

    public void SetLogCleanupEnabled(bool enabled)
    {
        if (LogCleanupEnabled == enabled)
            return;

        settings = settings with { LogCleanupEnabled = enabled };
        SaveSettings();
        Log(LogLevel.Normal, "日志", enabled ? "已开启定期清理" : "已关闭定期清理");
    }

    public void SetLogRetentionDays(int days)
    {
        days = Math.Clamp(days, 1, 3650);
        if (LogRetentionDays == days)
            return;

        settings = settings with { LogRetentionDays = days };
        SaveSettings();
    }

    public void OpenLogDirectory()
    {
        try
        {
            var path = store.EnsureLogDirectory();
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log(LogLevel.Error, "日志", $"无法打开日志文件夹：{error.Message}");
        }
    }

    public void SetAccentThemeKey(string key)
    {
        if (!AccentThemeManager.IsKnownKey(key) || AccentThemeKey == key)
            return;

        settings = settings with { AccentThemeKey = key };
        SaveSettings();
    }

    public void SetThemeModeKey(string key)
    {
        if (!ThemeManager.IsKnownKey(key) || ThemeModeKey == key)
            return;

        settings = settings with { ThemeModeKey = key };
        SaveSettings();
    }

    public void SetBackgroundReel(bool enabled)
    {
        if (enabled == BackgroundReel || CalibrationRunning)
            return;
        ReleaseFishingInput();
        settings = settings with { BackgroundReel = enabled };
        SaveSettings();
    }

    public void SetPatrolMethod(PatrolMethod method) => SetFishingOptions(FishingOptions with { PatrolMethod = method });

    public void SetFishingOptions(FishingOptions options)
    {
        if (options == FishingOptions || CalibrationRunning || running.ContainsKey(ModuleId.Fishing))
            return;
        settings = settings with { Fishing = options };
        SaveSettings();
    }

    private static Settings ApplyLegacyParameters(Settings current, LegacyFishingTemplate parameters) => current with
    {
        Fishing = parameters.Apply(current.Fishing ?? new()),
        BackgroundReel = parameters.Boolean("sw_bg_input", current.BackgroundReel),
        Fish = current.Fish with
        {
            Model = parameters.ModelName("model_path", current.Fish.Model),
            Threshold = parameters.Int("conf_fish", current.Fish.Threshold, 5, 95)
        },
        Line = current.Line with
        {
            Model = parameters.ModelName("segment_model_path", current.Line.Model),
            Threshold = parameters.Int("cat_e_threshold", current.Line.Threshold, 5, 95)
        },
        Region = ReadLegacyOcrRegion(current.Region ?? DefaultOcrRegion, parameters)
    };

    private static WindowRegion ReadLegacyOcrRegion(WindowRegion current, LegacyFishingTemplate parameters) =>
        new WindowRegion(
            parameters.Int("creature_ocr:region_x", current.X, 0, WindowRegion.ReferenceWidth - 1),
            parameters.Int("creature_ocr:region_y", current.Y, 0, WindowRegion.ReferenceHeight - 1),
            parameters.Int("creature_ocr:region_width", current.Width, 1, WindowRegion.ReferenceWidth),
            parameters.Int("creature_ocr:region_height", current.Height, 1, WindowRegion.ReferenceHeight)).Normalize();

    public void SetPreview(bool enabled)
    {
        if (PreviewVisible == enabled)
            return;
        PreviewVisible = enabled;
        if (!enabled)
            FishingPreview = null;
        UpdateCapture();
        Notify();
    }

    public void RefreshTargets()
    {
        if (running.Count > 0 || CalibrationRunning)
            return;
        identities.Clear();
        foreach (var identity in windows.ListWindows())
            identities[new WindowTarget(Guid.NewGuid().ToString(), $"{identity.Title} · {identity.Process}")] = identity;
        if (settings.Target is { } saved)
        {
            Target = identities.FirstOrDefault(entry => entry.Value == saved).Key ??
                new WindowTarget("saved", $"{saved.Title} · {saved.Process}");
            identities[Target] = saved;
        }
        else
        {
            Target = Default;
        }
        Targets = [Default, .. identities.Keys];
        Notify();
    }

    public void SelectTarget(WindowTarget? target)
    {
        if (target is null || target == Target || !Targets.Contains(target) || running.Count > 0 || CalibrationRunning)
            return;
        capture.Stop();
        FishingPreview = null;
        Target = target;
        settings = settings with { Target = identities.GetValueOrDefault(target) };
        SaveSettings();
        UpdateCapture();
        Log(LogLevel.Normal, "窗口", $"已选择{target.Name}");
    }

    public ModuleHotkey? GetModuleHotkey(ModuleId module) =>
        module == ModuleId.Fishing ? settings.FishingHotkey : settings.RecognitionHotkey;

    public void SetModuleHotkey(ModuleId module, ModuleHotkey? hotkey)
    {
        if (GetModuleHotkey(module) == hotkey)
            return;

        var candidate = module == ModuleId.Fishing
            ? settings with { FishingHotkey = hotkey }
            : settings with { RecognitionHotkey = hotkey };
        store.Write(SettingsFile, candidate);
        settings = candidate;
    }

    public void SetModuleRunning(ModuleId module, bool enabled)
    {
        if (!enabled)
        {
            if (running.TryGetValue(module, out var current))
            {
                phases[module] = "正在停止";
                current.Cancel();
                if (module == ModuleId.Fishing)
                    ReleaseFishingInput();
                Notify();
            }
            return;
        }
        if (running.ContainsKey(module) || module == ModuleId.Fishing && CalibrationRunning)
            return;

        var source = new CancellationTokenSource();
        var fishingLog = module == ModuleId.Fishing ? new FishingRunLog() : null;
        running.Add(module, source);
        phases[module] = "正在初始化";
        UpdateCapture();
        Log(LogLevel.Normal, ModuleName(module), fishingLog is null ? "已启动" : FishingStartMessage());
        Notify();
        _ = RunModuleAsync(module, source, fishingLog);
    }

    private async Task RunModuleAsync(ModuleId module, CancellationTokenSource source, FishingRunLog? fishingLog)
    {
        try
        {
            if (module == ModuleId.Recognition)
                await RunRecognitionAsync(source.Token);
            else
                await RunFishingAsync(source.Token, fishingLog);
            phases[module] = "已停止";
            Log(LogLevel.Normal, ModuleName(module), fishingLog?.Summary("正常结束") ?? "已停止");
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            phases[module] = "已停止";
            Log(LogLevel.Normal, ModuleName(module), fishingLog?.Summary(disposed ? "应用退出" : "用户停止") ?? "已停止");
        }
        catch (Exception error)
        {
            phases[module] = "运行失败";
            Log(LogLevel.Error, ModuleName(module), fishingLog?.Summary($"运行失败：{error.Message}") ?? error.Message);
        }
        finally
        {
            running.Remove(module);
            source.Dispose();
            UpdateCapture();
            Notify();
        }
    }

    private async Task RunRecognitionAsync(CancellationToken ct)
    {
        var modelDirectory = Path.Combine(AppContext.BaseDirectory, "assets", "ocr");
        var catalog = CreatureCatalog.Locations(GetCatalog());
        var history = new RecognitionHistory(catalog, totals, sessionCounts);
        UpdateCounts(catalog);
        using var recognizer = await Task.Run(() => new PaddleTextRecognizer(modelDirectory), ct);
        phases[ModuleId.Recognition] = "等待画面";
        Notify();
        long sequence = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var latest = capture.Latest;
            if (latest.Frame is { } frame && sequence != frame.Sequence)
            {
                sequence = frame.Sequence;
                var roi = Region;
                var text = await Task.Run(() => recognizer.Recognize(frame, roi), ct);
                ct.ThrowIfCancellationRequested();
                if (history.Observe(text) is { } name)
                {
                    totals = new(history.Total);
                    UpdateCounts(catalog);
                    settings = settings with { CreatureTotals = totals };
                    SaveSettings();
                    Log(LogLevel.Normal, "获取统计", $"已识别 {name}");
                }
                SetPhase(ModuleId.Recognition, "正在识别");
            }
            else if (latest.Frame is null)
            {
                SetPhase(ModuleId.Recognition, latest.Reason ?? "等待画面");
            }
            await Task.Delay(100, ct);
        }
    }

    private void UpdateCounts(IReadOnlyDictionary<string, string> catalog) => RecognitionGroups = sessionCounts
        .GroupBy(item => catalog.GetValueOrDefault(item.Key, "未收录"))
        .OrderBy(group => group.Key == "未收录").ThenBy(group => group.Key)
        .Select(group => new RecognitionCountGroup(group.Key, group
            .OrderByDescending(item => item.Value).ThenBy(item => item.Key)
            .Select(item => new RecognitionCount(item.Key, item.Value)).ToArray())).ToArray();

    public IReadOnlyList<CatalogEntry> GetCatalog() => settings.Catalog is { } imported
        ? CreatureCatalog.ReadLegacyEntries(imported)
        : store.Read<Dictionary<string, string>>(CatalogFile) is { } earlier
            ? earlier.Select(entry => new CatalogEntry(CreatureCatalog.StableId(entry.Value, entry.Key), entry.Key, entry.Value)).ToArray()
            : CreatureCatalog.ReadWorkbookEntries(Path.Combine(AppContext.BaseDirectory, "assets", "creature_catalog.xlsx"));

    public void SaveCatalog(IReadOnlyList<CatalogEntry> entries)
    {
        if (running.ContainsKey(ModuleId.Recognition))
            throw new InvalidOperationException("请先停止获取统计。");
        var document = CreatureCatalog.ToDocument(entries);
        ReplaceCatalog(settings with { Catalog = document }, CreatureCatalog.ReadLegacyEntries(document));
        Log(LogLevel.Normal, "获取统计", "已保存生物目录");
        Notify();
    }

    private void ReplaceCatalog(Settings candidate, IReadOnlyList<CatalogEntry> entries)
    {
        var byId = entries.ToDictionary(entry => entry.Id);
        var renames = GetCatalog().GroupBy(entry => entry.Name)
            .Where(group => group.Count() == 1 && byId.ContainsKey(group.First().Id))
            .ToDictionary(group => group.Key, group => byId[group.First().Id].Name);
        var renamedTotals = RenameCounts(totals, renames);
        var renamedSession = RenameCounts(sessionCounts, renames);
        candidate = candidate with { CreatureTotals = renamedTotals };
        store.Write(SettingsFile, candidate);
        settings = candidate;
        totals = renamedTotals;
        sessionCounts = renamedSession;
        UpdateCounts(CreatureCatalog.Locations(entries));
    }

    private static Dictionary<string, int> RenameCounts(Dictionary<string, int> counts, Dictionary<string, string> renames) =>
        counts.GroupBy(entry => renames.GetValueOrDefault(entry.Key, entry.Key))
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Value));

    public void ImportLegacy(string directory)
    {
        if (running.Count > 0 || CalibrationRunning)
            return;
        try
        {
            string? Find(string name) => new[] { Path.Combine(directory, "user_data", name),
                Path.Combine(directory, "ui", name), Path.Combine(directory, name) }.FirstOrDefault(File.Exists);
            var windowPath = Find("window_state.json");
            var catalogPath = Find("creature_catalog.json");
            var templatePath = Find("param_templates.json");
            if (windowPath is null && catalogPath is null && templatePath is null)
                throw new InvalidDataException("所选目录没有旧版窗口配置、模板或生物目录。");
            var candidate = settings;
            var importedTemplates = templates;
            IReadOnlyList<CatalogEntry>? importedCatalog = null;
            if (windowPath is not null)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(windowPath));
                var root = document.RootElement;
                string GetString(string key) => root.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
                var identity = new WindowIdentity(GetString("window_target_title"), GetString("window_target_process"), GetString("window_target_class"));
                candidate = candidate with { Target = GetString("window_target_mode") == "custom" && identity != new WindowIdentity("", "", "") ? identity : null };
                if (root.TryGetProperty("creature_ocr_roi", out var roi) && roi.ValueKind == JsonValueKind.Array &&
                    roi.GetArrayLength() == 4)
                    candidate = candidate with { Region = new WindowRegion(roi[0].GetInt32(), roi[1].GetInt32(),
                        roi[2].GetInt32(), roi[3].GetInt32()).Normalize() };
                var outer = new LegacyFishingTemplate("启动配置", root);
                candidate = ApplyLegacyParameters(candidate, outer);
                if (root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object)
                    candidate = ApplyLegacyParameters(candidate, new("启动配置", parameters));
                Backend? backend = GetString("inference_provider").ToLowerInvariant() switch
                {
                    "cpu" => Backend.CPU,
                    "dml" or "directml" => Backend.DirectML,
                    _ => null
                };
                if (backend is { } legacyBackend)
                    candidate = candidate with
                    {
                        Fish = candidate.Fish with { Backend = legacyBackend },
                        Line = candidate.Line with { Backend = legacyBackend }
                    };
            }
            if (catalogPath is not null)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
                importedCatalog = CreatureCatalog.ReadLegacyEntries(document.RootElement);
                candidate = candidate with { Catalog = document.RootElement.Clone() };
            }
            if (templatePath is not null)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(templatePath));
                importedTemplates = templates.Concat(ReadFishingTemplates(document.RootElement, out _))
                    .DistinctBy(template => template.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                candidate = candidate with
                {
                    Templates = WriteFishingTemplates(importedTemplates, ReadBuiltinVersion(settings.Templates)),
                    SelectedFishingTemplate = ResolveFishingTemplate(importedTemplates, candidate.SelectedFishingTemplate)
                };
            }
            if (importedCatalog is not null && (totals.Count > 0 || sessionCounts.Count > 0))
                ReplaceCatalog(candidate, importedCatalog);
            else
            {
                store.Write(SettingsFile, candidate);
                settings = candidate;
            }
            SetFishingTemplates(importedTemplates);
            capture.Stop();
            RefreshTargets();
            UpdateCapture();
            Log(LogLevel.Normal, "迁移", "已读取旧版数据");
        }
        catch (Exception error) when (IsConfigurationError(error))
        {
            Log(LogLevel.Error, "迁移", error.Message);
        }
    }

    private static bool IsConfigurationError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or ArgumentException;

    public void StopAll()
    {
        foreach (var module in running.Keys.ToArray())
            SetModuleRunning(module, false);
        SetCalibration(false);
    }

    private void UpdateCapture()
    {
        if (!disposed && (PreviewVisible || running.Count > 0 || CalibrationRunning))
        {
            capture.Start(TargetIdentity);
            timer.Start();
        }
        else
        {
            timer.Stop();
            capture.Stop();
            captureIssue = null;
        }
    }

    private void MonitorCapture()
    {
        var latest = capture.Latest;
        CheckFishingInput(latest.Frame);
        if (captureIssue != latest.Reason)
        {
            captureIssue = latest.Reason;
            if (captureIssue is not null)
                Log(LogLevel.Warning, "截图", captureIssue);
            else if (latest.Frame is not null)
                Log(LogLevel.Normal, "截图", "目标窗口已连接");
        }
    }

    private const string PreviewFile = "config/preview.json";

    private void LoadPreviewPreferences()
    {
        try { PreviewPreferences = store.Read<PreviewPreferences>(PreviewFile) ?? new(); }
        catch (Exception error) when (IsConfigurationError(error)) { Log(LogLevel.Warning, "预览", error.Message); }
    }

    public void SavePreviewPreferences(PreviewPreferences preferences)
    {
        if (preferences == PreviewPreferences)
            return;
        PreviewPreferences = preferences;
        try { store.Write(PreviewFile, preferences); }
        catch (Exception error) when (IsConfigurationError(error)) { Log(LogLevel.Warning, "预览", error.Message); }
    }

    private void SetPhase(ModuleId module, string phase)
    {
        if (phases.GetValueOrDefault(module) == phase)
            return;
        phases[module] = phase;
        Notify();
    }

    private void SaveSettings()
    {
        try { store.Write(SettingsFile, settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log(LogLevel.Error, "数据", error.Message); }
        Notify();
    }

    private void CleanupLogsIfNeeded()
    {
        if (!settings.LogCleanupEnabled)
            return;

        try
        {
            var removed = store.CleanupLogs(settings.LogRetentionDays);
            if (removed > 0)
                Log(LogLevel.Normal, "日志", $"已清理 {removed} 个过期日志文件");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Log(LogLevel.Warning, "日志", $"定期清理失败：{error.Message}");
        }
    }

    private void Log(LogLevel level, string source, string message)
    {
        List<LogEntry> added = [];
        lock (logWriteLock)
        {
            var entry = AddLogEntry(level, source, message);
            added.Add(entry);
            if (!logWriteFailed)
            {
                try { store.AppendLog($"{entry.Time:HH:mm:ss} [{entry.Level}] {source} {message}"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    logWriteFailed = true;
                    added.Add(AddLogEntry(LogLevel.Error, "数据", error.Message));
                }
            }
        }
        foreach (var entry in added)
            LogAdded?.Invoke(entry);
    }

    private LogEntry AddLogEntry(LogLevel level, string source, string message)
    {
        lock (logsLock)
        {
            var entry = new LogEntry(DateTime.Now, level, source, message, ++logSequence);
            logs.Insert(0, entry);
            if (logs.Count > 200)
                logs.RemoveRange(200, logs.Count - 200);
            return entry;
        }
    }

    private void Notify()
    {
        if (!disposed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string ModuleName(ModuleId module) => module == ModuleId.Fishing ? "钓鱼" : "获取统计";

    public void Dispose()
    {
        disposed = true;
        StopAll();
        timer.Stop();
        capture.Dispose();
        ReleaseFishingInput();
    }

    private sealed record Settings(WindowIdentity? Target, bool SafeMode, WindowRegion? Region, InferenceOptions Fish, InferenceOptions Line,
        bool BackgroundReel = false, FishingOptions? Fishing = null, JsonElement? Catalog = null, JsonElement? Templates = null,
        Dictionary<string, int>? CreatureTotals = null, bool RunAsAdministrator = false, string? SelectedFishingTemplate = null,
        ModuleHotkey? FishingHotkey = null, ModuleHotkey? RecognitionHotkey = null, string? AccentThemeKey = null,
        string? ThemeModeKey = null, bool LogCleanupEnabled = true, int LogRetentionDays = 3)
    {
        public static Settings Default { get; } = new(null, true, DefaultOcrRegion, new(Backend.DirectML, 50), new(Backend.CPU, 50));
    }
}
