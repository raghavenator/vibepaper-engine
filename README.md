# Vibepaper Engine

A live wallpaper app for Windows, built with C#, .NET 10 and WPF. It plays wallpapers behind the desktop icons, with a separate one on each monitor.

![An aurora over mountains and a lake, made with the Aurora template](docs/aurora.jpg)

| ![Dark blocks in rows, lit in red and purple](docs/wave-blocks.jpg) | ![Soft waves of color from pink to light blue](docs/gradient-waves.jpg) |
| --- | --- |

*Made in the app with the Aurora, Wave blocks and Gradient waves templates.*

**Status: early work in progress.**

## Working now

- Looping `.mp4` and `.webm` wallpapers, silent and cropped to fill each monitor
- Web wallpapers: any local HTML page, or a folder with an `index.html`
- Create tab: make your own animated wallpaper from a template, with a live preview. Templates: Aurora, Particles, Bouncing logo, Starfield, Gradient waves, Matrix rain, Bubbles and Wave blocks.
- A different wallpaper on each monitor, including portrait monitors, or one wallpaper that spans all of them
- Library of saved wallpapers with previews, and a map of your monitors to apply them to
- Pause, resume and clear, from the window or the tray icon
- Remembers what each monitor shows, also when a monitor is unplugged and comes back
- Can start with Windows, quietly in the tray
- Pauses the wallpaper on a monitor while a fullscreen app or game covers it
- The desktop layout used by Windows 11 24H2 and later. The older layout is implemented but not yet tested.

## Planned

- Wallpapers that react to the mouse or to sound

## Download

Get the latest zip from [Releases](https://github.com/raghavenator/vibepaper-engine/releases), extract all of it, and run `VibepaperEngine.exe`. It needs 64-bit Windows 11 or 10, and nothing else has to be installed on Windows 11.

The app isn't signed, so Windows may warn you the first time. Choose **More info**, then **Run anyway**.

## Run it from source

Needs 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/LiveWallpaper.App
```

Add a video, web page or folder, select it, and apply it to a monitor. The `samples` folder has a 4K test clip and a live web wallpaper, `aurora-clock`.

Closing the window keeps the wallpapers running. To quit, right-click the tray icon and choose Exit.

## Add a template

Drop a folder into `src/LiveWallpaper.App/Templates`. No C# needed:

- `index.html` draws the wallpaper. It can use `vibepaper.js`, which handles the settings, screen scaling and the FPS limit.
- `template.json` lists the settings. The app builds the controls from it. Types: `number`, `color`, `boolean`, `choice`, `text` and `image`.
- `preview.jpg` is the picture in the list (optional).

`Templates/Particles` is a complete example.

## Make a release

Update `.github/release-notes.md`, then push a version tag. GitHub builds the app and publishes it:

```powershell
git tag v0.1.0
git push origin v0.1.0
```

To build the same zip on your own PC, run `./build/package.ps1 -Version 0.1.0`. It ends up in `artifacts`.

## Where to look

| File | What it does |
|---|---|
| `Desktop/DesktopHost.cs` | Finds the layer behind the desktop icons and places windows in it |
| `Wallpapers/VideoRenderer.cs` | Plays a video on one monitor using VLC |
| `Wallpapers/LoopingMatroskaInput.cs` | Turns a video into an endless stream, so it loops without a pause |
| `Wallpapers/WebRenderer.cs` | Shows a local web page on one monitor using WebView2 |
| `Wallpapers/WallpaperLibrary.cs` | Saved wallpapers, one folder each with a `wallpaper.json` |
| `Wallpapers/WallpaperManager.cs` | Keeps track of one wallpaper per monitor, and follows monitor changes |
| `Generator/WallpaperTemplate.cs` | Reads a `template.json`, and checks and randomizes its values |
| `Generator/PropertyEditorBuilder.cs` | Builds the settings panel of a template |
| `Generator/WallpaperExporter.cs` | Turns a design into a saved wallpaper |
| `Services/SettingsService.cs` | Saves which monitor shows what, in `%AppData%\VibepaperEngine\settings.json` |
| `Services/FullscreenWatcher.cs` | Finds monitors covered by a fullscreen app |
| `Services/TrayService.cs` | The tray icon and its menu |

Video playback uses [LibVLCSharp](https://github.com/videolan/libvlcsharp) and LibVLC.

## License

[MIT](LICENSE). The libraries the app uses have their own licenses, listed in [build/licenses](build/licenses/README.txt).
