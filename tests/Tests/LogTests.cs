using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using XXB.Desktop;
using XXB.Desktop.Controls;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;
using XXB.Windows.Storage;

internal static partial class Program
{
    private static void TestLogs()
    {
        var root = Path.Combine(AppContext.BaseDirectory, $"log-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var store = new PortableStore(Path.Combine(root, "working"));
            using (var setup = new WorkingSession(store))
            {
                Check(setup.LogRetentionDays == 0,
                    "new working sessions default to zero log-retention days");
                setup.SetLogRetentionDays(3);
            }
            Console.WriteLine("PASS new working sessions default to zero log-retention days");
            var staleLog = Path.Combine(store.LogDirectory, "stale.log");
            Directory.CreateDirectory(store.LogDirectory);
            File.WriteAllText(staleLog, "stale");
            File.SetLastWriteTime(staleLog, DateTime.Now.AddDays(-40));
            using (var session = new WorkingSession(store))
            {
                Check(!File.Exists(staleLog), "startup removes log files older than the configured default retention");
                var changed = 0;
                var added = 0;
                session.Changed += (_, _) => changed++;
                session.LogAdded += _ => added++;
                var path = Path.Combine(store.DataDirectory, "logs", $"{DateTime.Today:yyyy-MM-dd}.log");
                var beforeDiskLines = File.ReadAllLines(path).Length;
                var log = typeof(WorkingSession).GetMethod("Log", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("WorkingSession.Log was not found.");

                for (var index = 0; index < 205; index++)
                    log.Invoke(session, [LogLevel.Normal, "测试", $"落盘 {index}"]);

                var snapshot = session.Logs;
                Check(changed == 0 && added == 205, "log writes raise LogAdded without a session-state change");
                Check(snapshot.Count == 200 && snapshot[0].Sequence > snapshot[^1].Sequence,
                    "the session exposes a newest-first, sequence-stable 200-entry snapshot");
                Check(File.ReadAllLines(path).Length == beforeDiskLines + 205,
                    "all log entries continue to append to the daily file");
                var changesBeforeTemplate = changed;
                var logsBeforeTemplate = added;
                session.ApplyFishingTemplate("湖钓");
                Check(changed == changesBeforeTemplate + 1 && added == logsBeforeTemplate + 1 &&
                    session.SelectedFishingTemplate == "湖钓",
                    "template state still raises one session change alongside its separate log event");

                session.SetFishingOptions(session.FishingOptions with
                {
                    AutoPatrol = false, AutoFind = false, Cast = false, Reel = false, Stamina = false
                });
                session.SetModuleRunning(ModuleId.Fishing, true);
                session.SetModuleRunning(ModuleId.Fishing, false);
                Check(PumpUntil(() => !session.GetModule(ModuleId.Fishing).IsRunning, 1500),
                    "the fishing session completes after cancellation");
                var fishing = session.Logs.Where(entry => entry.Source == "钓鱼").Take(2).Reverse().ToArray();
                Check(fishing.Length == 2 &&
                    fishing[0].Message == "已启动｜模板：湖钓｜安全模式：开启｜启用项：无" &&
                    fishing[1].Level == LogLevel.Normal && fishing[1].Message == "用户停止",
                    "fishing start and cancellation are logged without a runtime");
                var diskLines = File.ReadAllLines(path);
                Check(fishing.All(entry => diskLines.Any(line => line.EndsWith(entry.Message))),
                    "fishing lifecycle messages also reach the daily file");

                session.SetLogCleanupEnabled(false);
                session.SetLogRetentionDays(3);
            }

            using (var reopened = new WorkingSession(store))
            {
                Check(!reopened.LogCleanupEnabled && reopened.LogRetentionDays == 3,
                    "log cleanup settings persist across sessions");
                reopened.SetLogCleanupEnabled(true);
            }

            var recentOldLog = Path.Combine(store.LogDirectory, "not-yet-due.log");
            File.WriteAllText(recentOldLog, "stale");
            File.SetLastWriteTime(recentOldLog, DateTime.Now.AddDays(-40));
            using (var reopened = new WorkingSession(store))
            {
                Check(reopened.LogCleanupEnabled && reopened.LogRetentionDays == 3 &&
                    !File.Exists(recentOldLog),
                    "startup removes files older than the configured retention period");
            }

            var zeroLog = Path.Combine(store.LogDirectory, "zero-retention.log");
            var nonLogFile = Path.Combine(store.LogDirectory, "keep.txt");
            var zeroRetention = new WorkingSession(store);
            try
            {
                zeroRetention.SetLogRetentionDays(0);
                File.WriteAllText(zeroLog, "remove on exit");
                File.WriteAllText(nonLogFile, "keep");
                Check(zeroRetention.LogRetentionDays == 0 && File.Exists(zeroLog),
                    "zero retention keeps log files while the application is running");
            }
            finally
            {
                zeroRetention.Dispose();
            }
            var lateLog = typeof(WorkingSession).GetMethod("Log", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("WorkingSession.Log was not found.");
            lateLog.Invoke(zeroRetention, [LogLevel.Normal, "测试", "退出后的迟到日志"]);
            Check(!File.Exists(zeroLog) && File.Exists(nonLogFile) &&
                !Directory.EnumerateFiles(store.LogDirectory, "*.log").Any(),
                "zero retention removes logs on disposal and blocks late writes without deleting non-log files");

            File.WriteAllText(zeroLog, "left from an unclean exit");
            File.SetLastWriteTime(zeroLog, DateTime.Now.AddDays(-40));
            using (var zeroRetentionReopened = new WorkingSession(store))
            {
                Check(zeroRetentionReopened.LogRetentionDays == 0 && File.Exists(zeroLog),
                    "zero retention does not remove logs at startup");
                zeroRetentionReopened.SetLogCleanupEnabled(false);
            }
            Check(File.Exists(zeroLog),
                "disabling automatic cleanup preserves logs on exit even when retention is zero");

            TestLogFailuresAndShutdown(root, lateLog);

            var app = new App();
            app.InitializeComponent();
            var preview = new PreviewSession();
            var viewModel = new WorkbenchViewModel(preview);
            Check(preview.LogRetentionDays == 0 &&
                viewModel.LogCleanupStatus == "软件正常退出时删除全部日志文件",
                "the default retention and cleanup policy are shown on the log settings page");
            preview.SetLogRetentionDays(3);
            Check(viewModel.LogCleanupStatus == "保留最近 3 天的日志，启动时清理更早的文件",
                "the log settings page explains non-zero retention cleanup");
            var broadRefreshes = 0;
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is null)
                    broadRefreshes++;
            };
            var append = typeof(PreviewSession).GetMethod("Append", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("PreviewSession.Append was not found.");
            void Add(string message) => append.Invoke(preview, [LogLevel.Normal, "测试", message]);

            Add("hidden-before-entry");
            Check(broadRefreshes == 0 && viewModel.Logs.Count == 0,
                "hidden log events do not refresh the workbench or mutate its log collection");
            for (var index = 0; index < 205; index++)
                Add($"缓存 {index}");
            Check(preview.Logs.Count == 200, "preview sessions use the same bounded log retention");

            viewModel.Navigate.Execute("Debug");
            viewModel.DebugTab = 0;
            var window = new MainWindow { DataContext = viewModel };
            app.MainWindow = window;
            window.Show();
            window.UpdateLayout();
            var viewer = FindVisual<LogViewer>(window)
                ?? throw new InvalidOperationException("LogViewer was not created.");
            var scroll = FindVisual<ScrollViewer>(viewer)
                ?? throw new InvalidOperationException("Log scroll viewer was not created.");
            Check(PumpUntil(() => viewer.IsLoaded && scroll.ScrollableHeight > 0, 1500) &&
                viewModel.Logs.Count == 200 && viewModel.Logs[^1].Message == "缓存 204" &&
                viewer.IsFollowingLatest && viewer.UnreadCount == 0,
                "entering the log tab catches up the retained history and starts at the latest entry");

            var refreshesBeforeLiveLog = broadRefreshes;
            Add("active-follow");
            Check(PumpUntil(() => viewModel.Logs[^1].Message == "active-follow", 1500) &&
                viewer.IsFollowingLatest && viewer.UnreadCount == 0 && broadRefreshes == refreshesBeforeLiveLog,
                "active log updates are batched without broadcasting a ViewModel refresh and follow the tail");

            scroll.ScrollToTop();
            Check(PumpUntil(() => !viewer.IsFollowingLatest, 800), "scrolling upward pauses automatic following");
            Add("unread-one");
            Add("unread-two");
            Add("unread-three");
            Check(PumpUntil(() => viewModel.Logs[^1].Message == "unread-three" && viewer.UnreadCount == 3, 1500) &&
                !viewer.IsFollowingLatest && scroll.VerticalOffset <= 1,
                "new entries accumulate an unread count without moving the reader's scroll position");

            var jump = FindVisual<Button>(viewer,
                button => AutomationProperties.GetAutomationId(button) == "JumpToLatestLogs")
                ?? throw new InvalidOperationException("Jump-to-latest button was not created.");
            jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
            Check(PumpUntil(() => viewer.IsFollowingLatest && viewer.UnreadCount == 0 &&
                scroll.ScrollableHeight - scroll.VerticalOffset <= 8, 1000),
                "jump-to-latest restores tail following and clears the unread count");

            viewModel.Navigate.Execute("Run");
            var hiddenCount = viewModel.Logs.Count;
            var refreshesBeforeHiddenLog = broadRefreshes;
            Add("hidden-after-exit");
            PumpUntil(() => false, 250);
            Check(viewModel.Logs.Count == hiddenCount && broadRefreshes == refreshesBeforeHiddenLog,
                "leaving the log tab stops list updates while background log events continue");
            viewModel.Navigate.Execute("Debug");
            Check(viewModel.Logs.Count == 200 && viewModel.Logs[^1].Message == "hidden-after-exit",
                "returning to the log tab synchronizes the latest retained snapshot");

            viewModel.DebugTab = 1;
            window.UpdateLayout();
            var retentionInput = FindVisual<IntegerBox>(window,
                item => AutomationProperties.GetName(item) == "日志保留天数");
            Check(retentionInput?.Minimum == 0,
                "the log settings input accepts zero days");

            window.Close();
            app.Shutdown();
            Console.WriteLine("PASS separated log events, disk retention, visibility catch-up, bounded updates and scroll following");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void TestLogFailuresAndShutdown(string root, MethodInfo log)
    {
        var store = new PortableStore(Path.Combine(root, "shutdown"));
        using var session = new WorkingSession(store);
        session.SetLogRetentionDays(3);
        var dailyLog = Path.Combine(store.LogDirectory, $"{DateTime.Today:yyyy-MM-dd}.log");
        void Add(string message) => log.Invoke(session, [LogLevel.Normal, "测试", message]);

        using (File.Open(dailyLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Add("首次写入失败");
            Add("连续写入失败");
        }
        Add("写入已恢复");
        Check(session.Logs.Count(entry => entry.Message.StartsWith("日志写入失败：", StringComparison.Ordinal)) == 1 &&
            session.Logs.Any(entry => entry.Message == "连续写入失败") &&
            File.ReadLines(dailyLog).Any(line => line.EndsWith("写入已恢复", StringComparison.Ordinal)),
            "logging retries after an I/O error and reports only one warning per failure streak");

        session.SetFishingOptions(session.FishingOptions with
        {
            AutoPatrol = false, AutoFind = false, Cast = false, Reel = false, Stamina = false
        });
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            session.SetModuleRunning(ModuleId.Fishing, true);
            Check(session.GetModule(ModuleId.Fishing).IsRunning, "fishing is active before shutdown");
            var shutdown = session.ShutdownAsync();
            Check(PumpUntil(() => shutdown.IsCompleted, 2500) && shutdown.GetAwaiter().GetResult() is null &&
                !session.GetModule(ModuleId.Fishing).IsRunning &&
                File.ReadLines(dailyLog).Any(line => line.EndsWith("钓鱼 应用退出", StringComparison.Ordinal)),
                "shutdown waits for the active module to record its exit before stopping disk writes");
            Add("收尾后的迟到日志");
            Check(!File.ReadLines(dailyLog).Any(line => line.EndsWith("收尾后的迟到日志", StringComparison.Ordinal)),
                "shutdown seals the disk log once module cleanup completes");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        var cleanupStore = new PortableStore(Path.Combine(root, "locked-cleanup"));
        using var cleanupSession = new WorkingSession(cleanupStore);
        var heldLog = Path.Combine(cleanupStore.LogDirectory, "000-locked.log");
        var removableLog = Path.Combine(cleanupStore.LogDirectory, "zzz-removable.log");
        File.WriteAllText(heldLog, "locked");
        File.WriteAllText(removableLog, "remove");
        using (File.Open(heldLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failure = cleanupSession.ShutdownAsync().GetAwaiter().GetResult();
            Check(failure?.Contains("000-locked.log", StringComparison.Ordinal) == true &&
                cleanupSession.Logs.Any(entry => entry.Level == LogLevel.Warning && entry.Message == failure) &&
                File.Exists(heldLog) && !File.Exists(removableLog),
                "exit cleanup reports locked files and still deletes the remaining logs");
        }
    }
}
