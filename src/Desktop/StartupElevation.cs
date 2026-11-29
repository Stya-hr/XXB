using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using XXB.Windows.Storage;

namespace XXB.Desktop;

internal static class StartupElevation
{
    private const int ErrorCancelled = 1223;

    public static bool TryEnsure(IReadOnlyList<string> args)
    {
        if (args.Contains("--ui-preview") || IsAdministrator() || !IsEnabled(args.Contains("--development")))
            return true;

        try
        {
            var executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("无法确定当前程序路径。");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory
            };
            foreach (var argument in args)
                start.ArgumentList.Add(argument);
            Process.Start(start);
            return false;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == ErrorCancelled)
        {
            MessageBox.Show("未获得管理员权限，软件未启动。", "XXB", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        catch (Exception error)
        {
            MessageBox.Show($"管理员启动失败：{error.Message}", "XXB", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static bool IsEnabled(bool development)
    {
        try
        {
            var settings = PortableStore.ForApplication(development).Read<JsonElement>("config/settings.json");
            if (settings.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var property in settings.EnumerateObject())
            {
                if (string.Equals(property.Name, "RunAsAdministrator", StringComparison.OrdinalIgnoreCase))
                    return property.Value.ValueKind == JsonValueKind.True;
            }
        }
        catch
        {
            // The normal session reports configuration errors; startup elevation should not hide them.
        }

        return false;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.IsAuthenticated &&
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
