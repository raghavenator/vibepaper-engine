using System.IO;
using System.Security;
using Microsoft.Win32;

namespace LiveWallpaper.App.Services;

/// <summary>
/// Starts the app when the user signs in. Windows keeps a list of such programs per user in the registry. It is
/// also what Task Manager shows under "Startup apps".
/// </summary>
internal static class StartupService
{
    /// <summary>Start in the tray, without opening the window.</summary>
    public const string BackgroundArgument = "--background";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Where Windows notes which entries were switched off in Task Manager or Settings.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArgument}";

    /// <summary>Reads the registry every time, because it can be changed outside the app as well.</summary>
    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                if (run?.GetValue(AppPaths.AppName) is not string)
                    return false;
                // The first byte is even when it is allowed to start, and odd when the user switched it off.
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return approved?.GetValue(AppPaths.AppName) is not byte[] { Length: > 0 } state || state[0] % 2 == 0;
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                Log.Write($"The startup setting could not be read: {ex.Message}");
                return false;
            }
        }
    }

    /// <exception cref="InvalidOperationException">With a message fit to show the user.</exception>
    public static void Set(bool enabled)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                run.SetValue(AppPaths.AppName, Command);
            else
                run.DeleteValue(AppPaths.AppName, throwOnMissingValue: false);

            // Also forget an earlier "off" from Task Manager. It would silently win from what was chosen here.
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(AppPaths.AppName, throwOnMissingValue: false);
            Log.Write($"Start with Windows: {(enabled ? "on" : "off")}.");
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Windows didn't allow changing the startup setting: {ex.Message}");
        }
    }

    /// <summary>Follows the app when its folder was moved: the list would keep pointing to the old place.</summary>
    public static void RepairPath()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(AppPaths.AppName) is not string command || command == Command)
                return;
            var oldPath = command.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (File.Exists(oldPath))
                return; // another copy of the app that still exists: leave the choice to the user
            run.SetValue(AppPaths.AppName, Command);
            Log.Write("Updated the startup entry, because the app was moved.");
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            Log.Write($"The startup entry could not be checked: {ex.Message}");
        }
    }
}
