using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;

namespace XXB.Desktop;

public partial class MainWindow
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly Dictionary<ModuleRow, HotkeyRegistration> moduleHotkeys = [];
    private HwndSource? hotkeySource;
    private int nextHotkeyId;
    private ModuleHotkeyDialog? hotkeyDialog;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hotkeySource = (HwndSource)PresentationSource.FromVisual(this);
        hotkeySource.AddHook(HandleHotkey);
        if (DataContext is WorkbenchViewModel viewModel)
            RestoreModuleHotkeys(viewModel);
    }

    internal void EditModuleHotkey(ModuleRow module)
    {
        var dialog = new ModuleHotkeyDialog(module.Name, module.Hotkey, hotkey => ChangeModuleHotkey(module, hotkey))
        {
            Owner = this
        };
        hotkeyDialog = dialog;
        try { dialog.ShowDialog(); }
        finally { hotkeyDialog = null; }
    }

    internal string? ChangeModuleHotkey(ModuleRow module, ModuleHotkey? hotkey)
    {
        if (hotkeySource is not { } source || DataContext is not WorkbenchViewModel viewModel ||
            !viewModel.Modules.Contains(module))
            return "无法设置热键。";

        HotkeyRegistration? replacement = null;
        if (hotkey is { } value && (!moduleHotkeys.TryGetValue(module, out var current) || current.Hotkey != value))
        {
            if (!value.IsSupported())
                return "无法使用此热键。";
            if (viewModel.Modules.Any(other => other != module && other.Hotkey == value))
                return "此热键已分配给另一个模块。";
            replacement = TryRegister(source.Handle, value);
            if (replacement is null)
                return "此热键不可用或已被占用。";
        }

        try
        {
            module.SaveHotkey(hotkey);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (replacement is { } registration)
                UnregisterHotKey(source.Handle, registration.Id);
            return "无法保存热键设置。";
        }

        if (hotkey is null || replacement is not null)
        {
            if (moduleHotkeys.Remove(module, out var old))
                UnregisterHotKey(source.Handle, old.Id);
            if (replacement is { } registration)
                moduleHotkeys.Add(module, registration);
        }
        module.SetHotkeyError(null);
        return null;
    }

    private void RestoreModuleHotkeys(WorkbenchViewModel viewModel)
    {
        if (hotkeySource is not { } source)
            return;

        foreach (var module in viewModel.Modules)
        {
            module.SetHotkeyError(null);
            if (module.Hotkey is not { } hotkey)
                continue;

            if (hotkey.IsSupported() && TryRegister(source.Handle, hotkey) is { } registration)
                moduleHotkeys.Add(module, registration);
            else
                module.SetHotkeyError("此热键不可用或已被占用。");
        }
    }

    private HotkeyRegistration? TryRegister(nint window, ModuleHotkey hotkey)
    {
        do
        {
            nextHotkeyId = nextHotkeyId % 0xBFFF + 1;
        }
        while (moduleHotkeys.Values.Any(entry => entry.Id == nextHotkeyId));

        var virtualKey = KeyInterop.VirtualKeyFromKey(hotkey.Key);
        return RegisterHotKey(window, nextHotkeyId, (uint)hotkey.Modifiers | NoRepeat, (uint)virtualKey)
            ? new HotkeyRegistration(nextHotkeyId, hotkey)
            : null;
    }

    private nint HandleHotkey(nint window, int message, nint id, nint data, ref bool handled)
    {
        if (message != HotkeyMessage)
            return 0;

        var hotkey = new ModuleHotkey(KeyInterop.KeyFromVirtualKey((int)data >> 16), (ModifierKeys)((int)data & 0xF));
        foreach (var (module, registration) in moduleHotkeys)
        {
            if (registration.Id != id || registration.Hotkey != hotkey)
                continue;

            handled = true;
            if (hotkeyDialog is { } dialog)
                dialog.CaptureRegisteredHotkey(hotkey);
            else if (module.Toggle.CanExecute(null))
                module.Toggle.Execute(null);
            break;
        }
        return 0;
    }

    private void UnregisterModuleHotkeys()
    {
        if (hotkeySource is { } source)
            foreach (var registration in moduleHotkeys.Values)
                UnregisterHotKey(source.Handle, registration.Id);
        moduleHotkeys.Clear();
    }

    private void ReleaseModuleHotkeys()
    {
        UnregisterModuleHotkeys();
        hotkeySource?.RemoveHook(HandleHotkey);
        hotkeySource = null;
    }

    private readonly record struct HotkeyRegistration(int Id, ModuleHotkey Hotkey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
