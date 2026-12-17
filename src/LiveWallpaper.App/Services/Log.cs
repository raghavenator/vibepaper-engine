using System.IO;

namespace LiveWallpaper.App.Services;

/// <summary>Tiny logger: one file per run, plus an event so the UI can show lines live.</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(AppPaths.LocalData, "log.txt");

    public static event Action<string>? LineWritten;

    static Log()
    {
        Directory.CreateDirectory(AppPaths.LocalData);
        File.WriteAllText(FilePath, "");
    }

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff}  {message}";
        lock (Gate)
        {
            try { File.AppendAllText(FilePath, line + Environment.NewLine); }
            catch (IOException) { /* logging must never take the app down */ }
        }
        LineWritten?.Invoke(line);
    }
}
