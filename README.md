# Picture Curator

A fast, minimal Windows 11 photo-culling app. Open a folder, look at each photo at full
resolution, press **P** to move it into `Selection`, **X** to move it into `Rejected`, or skip it.
No catalogues, imports, editing, accounts or network access.

## Download

**[⬇ Download Picture Curator for Windows (zip, ~75 MB)](https://github.com/zhulietayaneva/PictureCurator/releases/latest/download/PictureCurator-v1.1-win-x64.zip)**

1. Right-click the downloaded zip → **Extract All**.
2. Open the extracted folder and double-click **PictureCurator.exe**. No install needed.
3. If Windows shows "Windows protected your PC", click **More info → Run anyway** (the app isn't code-signed).

To view RAW files such as CR3, install the free **Raw Image Extension** from the Microsoft Store.
All versions are on the [Releases page](https://github.com/zhulietayaneva/PictureCurator/releases).

You can also pass a folder or a photo on the command line, or drag a folder onto the window.

## What's new in v1.1

- **Redesigned interface**: one custom title bar with folder breadcrumbs and position, larger
  Reject / Skip / Select buttons with key caps that flash when used, zoom controls on the photo,
  a filmstrip that keeps each photo's shape, and an info panel that leads with focal length,
  aperture, shutter and ISO. Settings are split into four tabs.
- **Grid view**: press `G` (or the title-bar button) to see the folder as thumbnails. Click to
  highlight, double-click or `Enter` to open a photo, `Esc` to go back. Select, Reject, Skip and
  Undo work in the grid too.
- **Open folder in the sidebar**: the opened folder with its `Selection` and `Rejected` folders and
  photo counts. Click one to browse it as a grid.
- **Open dialog shows photos** (`Ctrl+O`): pick a photo to open its folder at that photo, or press
  Open with nothing selected to open the folder shown.
- Selecting a photo while looking at `Rejected` moves it to the opened folder's `Selection`.

---

## RAW rendering: how it matches Microsoft Photos

**How Photos renders CR3.** Windows has no RAW support of its own. Microsoft Photos decodes CR3
through the **Microsoft Raw Image Extension** (`Microsoft.RawImageExtension`, a Windows Imaging
Component codec built on LibRaw + Little CMS). Photos first shows the camera's embedded JPEG, then
replaces it with this codec's full-resolution decode (6264 × 4180 for an EOS RP, larger than the
6240 × 4160 embedded JPEG). That second image is the "fully loaded" look.

**What this app does.** It doesn't use its own RAW engine. It calls **the same codec** through the
same Windows API (`Windows.Graphics.Imaging`), at full resolution, and applies EXIF orientation
the way Photos does (the codec returns un-rotated pixels plus an orientation tag). FastRawViewer and
similar tools use their own RAW processing or the embedded JPEG, which is why they look different.

**Validation** (Canon EOS RP sample files from raw.pixls.us, regular RAW and C-RAW, on this PC):

| Comparison (on-screen pixels, 0–255 scale)             | Mean RGB difference | 95th percentile |
|--------------------------------------------------------|--------------------:|----------------:|
| Picture Curator vs Microsoft Photos, CR3 RAW           | 0.53                | 2               |
| Picture Curator vs Microsoft Photos, CR3 C-RAW         | 0.53                | 2               |
| Canon's embedded JPEG vs Microsoft Photos (for reference) | 17.6             | 31              |

Average colour/brightness matches within 0.1 level. The small remaining difference comes from the
two apps downscaling to different on-screen sizes. Orientation was checked with a portrait-tagged file.

**Caveats**
- The match depends on the Raw Image Extension being installed (it is here, v2.5.42). If Microsoft
  updates the codec, Photos and this app change together.
- Like Photos, the app outputs the codec's sRGB image. Both apps were measured side by side on this display.
- A 26 MP CR3 takes about 1.5 s to decode, the same as Photos. The app hides this by decoding the next
  photos in the background, so at a normal culling pace each photo appears instantly.

## Keyboard shortcuts (all customisable in Settings)

| Action                          | Default   |
|---------------------------------|-----------|
| Select (move to Selection)      | `P`       |
| Reject (move to Rejected)       | `X`       |
| Skip (leave in place, next)     | `Space`   |
| Next / previous photo           | `→` / `←` (mouse back/forward buttons too) |
| First / last                    | `Home` / `End` |
| Undo last move                  | `Ctrl+Z` (repeatable, whole session) |
| Toggle fit / 100%               | `Z`, or click the photo |
| Zoom in / out                   | `Ctrl+=` / `Ctrl+-`, or mouse wheel |
| Fullscreen                      | `F` or `F11`, `Esc` to leave |
| Filmstrip / folders / info      | `F6` / `F7` / `I` |
| Grid view                       | `G`, `Esc` to leave |
| Open folder / refresh           | `Ctrl+O` / `F5` |
| Show file in Explorer           | `Ctrl+E` |
| Settings                        | `Ctrl+,` |

Holding down P, X or Ctrl+Z never repeats the action; only navigation and zoom repeat.

## File safety

- Moves are plain renames inside the same drive. File bytes, timestamps and metadata are untouched.
- Nothing is ever deleted and nothing is ever overwritten. If `Selection\IMG_0001.CR3` already exists,
  the incoming photo becomes `IMG_0001 (2).CR3`, and its JPEG/XMP get the same suffix.
- RAW + JPEG pairs and sidecars (`.xmp`, `IMG_0001.CR3.xmp`, …) move together as a group. If any file
  of the group can't be moved, the files already moved go back.
- Undo refuses to overwrite: if a file with the original name has appeared since, nothing changes.
- Every move and undo is logged to `%LOCALAPPDATA%\PictureCurator\moves.log`.
- `Selection` and `Rejected` are never part of the queue (only the folder's own files are listed).
  If you open one of them directly, the app goes into review mode: in `Rejected`, *Select* moves a
  photo to the sibling `Selection` folder, and the other way round.

## Settings

Stored in `%APPDATA%\PictureCurator\settings.json`: destination folder names, RAW+JPEG pairing,
sidecar extensions, sort order (name / date modified), preload depth, placeholder thumbnail,
keep-zoom-when-navigating, reopen last folder, panel visibility, window position and shortcuts.

## Performance notes

- Startup takes about 0.6 s. Folders with thousands of files open instantly, and the filmstrip is virtualised.
- Preloading defaults to 2 photos ahead and 1 behind, using 2 decoder threads. Each decoded
  26 MP photo uses about 100 MB, and total memory levels off at about 1 GB. Lower the preload in Settings to use less.
- Filmstrip thumbnails come from the Windows thumbnail cache (the same one Explorer uses).

## Building

Requires the .NET 10 SDK.

```powershell
dotnet publish PictureCurator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -o dist
```

The `dist` folder is self-contained: no .NET install is needed on the target machine. The exe needs
the five native WPF DLLs that sit next to it.

Tests (file safety, helpers, and UI tests that drive the built app on a temp folder):

```powershell
dotnet test tests/PictureCurator.Tests
```
