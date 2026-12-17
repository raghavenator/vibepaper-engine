namespace LiveWallpaper.App.Services;

/// <summary>
/// Makes sure only one copy of the app runs. A second copy asks the first one to do something (normally: show
/// its window) and then quits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _show = new(false, EventResetMode.AutoReset, $@"Local\{AppPaths.AppName}.Show");
    private readonly EventWaitHandle _exit = new(false, EventResetMode.AutoReset, $@"Local\{AppPaths.AppName}.Exit");
    private readonly Mutex _mutex;
    private readonly bool _isFirst;

    public SingleInstance() => _mutex = new Mutex(false, $@"Local\{AppPaths.AppName}.Running", out _isFirst);

    public bool IsFirst => _isFirst;

    /// <summary>For the second copy: passes the request on.</summary>
    public void SignalFirst(bool exit) => (exit ? _exit : _show).Set();

    /// <summary>For the first copy. The callbacks arrive on a background thread.</summary>
    public void Listen(Action show, Action exit)
    {
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);
        ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => exit(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose() => _mutex.Dispose();
}
