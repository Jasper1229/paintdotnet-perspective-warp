# Perspective Warp for Paint.NET

Drag the corners of an image right on the Paint.NET canvas to put it into perspective, like Photoshop's Distort. Handy for putting a picture on a billboard, sign or screen.

It adds two items to the **Effects** menu:

- **Perspective Warp**: drag the corners, edges or middle, and the image warps live. It uses your selection, or the whole layer if nothing is selected.
- **Quadrilateral Select**: drag four handles to make a four-cornered selection. Perspective Warp then starts from those corners, so you can also flatten something slanted.

## Install

1. Close Paint.NET.
2. Download `PerspectiveWarp.dll` from the [latest release](../../releases/latest).
3. Put it in `Documents\paint.net App Files\Effects`. Create the folders if they don't exist.
4. If Windows blocks it, right-click the file, choose **Properties**, tick **Unblock**, and click OK.
5. Open Paint.NET.

## Controls

| Input | Action |
| --- | --- |
| Drag a corner, edge or the middle | Move it (hold Shift to lock the direction) |
| Arrow keys | Nudge the last handle by 1 px (Shift: 10 px) |
| Enter / Esc | Apply / cancel |
| Ctrl+Z | Undo the last drag |
| Ctrl + / Ctrl - or Ctrl+wheel | Zoom |
| Wheel | Scroll (Shift: sideways) |
| Middle-drag or Space+drag | Pan |

## Good to know

- Tested only on Paint.NET 5.2.1. It was built against 5.1.12, but the finished version was never tested there.
- It's unofficial and uses Paint.NET's internals, so an update could break it.
- Development was assisted by Claude.

## Build

The released DLL was built with the .NET 9 SDK against a copy of Paint.NET 5.1.12:

```
dotnet build PerspectiveWarp -c Release -p:PdnDir="C:\path\to\paint.net-5.1.12"
```

Paint.NET 5.2 runs on .NET 11, so building against it needs the .NET 11 SDK.

`WarpTest` checks the warp math and doesn't need Paint.NET:

```
dotnet run --project WarpTest -c Release -- preview.png
```
