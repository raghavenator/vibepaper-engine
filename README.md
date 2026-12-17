# Vibepaper Engine

A live wallpaper app for Windows, built with C#, .NET 10 and WPF. It plays wallpapers behind the desktop icons, with a separate one on each monitor.

**Status: early work in progress.**

## Working now

- Looping `.mp4` and `.webm` wallpapers, silent and cropped to fill each monitor
- A different video on each monitor, including portrait monitors
- Pause, resume and clear
- The desktop layout used by Windows 11 24H2 and later. The older layout is implemented but not yet tested.

## Planned

- Web (HTML) wallpapers
- Library with saved wallpapers and per-monitor assignments
- Tray icon, saved settings, pausing for fullscreen apps, monitor plug/unplug handling
- Built-in generator for animated wallpapers

## Run it

Needs 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/LiveWallpaper.App
```

Click **Choose video...** and pick a file. There is a 4K test clip in `samples`.

## Where to look

| File | What it does |
|---|---|
| `Desktop/DesktopHost.cs` | Finds the layer behind the desktop icons and places windows in it |
| `Wallpapers/VideoRenderer.cs` | Plays a video on one monitor using VLC |
| `Wallpapers/LoopingMatroskaInput.cs` | Turns a video into an endless stream, so it loops without a pause |
| `Wallpapers/WallpaperManager.cs` | Keeps track of one wallpaper per monitor |

Video playback uses [LibVLCSharp](https://github.com/videolan/libvlcsharp) and LibVLC.
