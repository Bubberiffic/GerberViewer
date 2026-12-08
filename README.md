# Gerber Viewer

A Windows desktop app that previews a PCB from its Gerber files: top, bottom, both sides, and a 3D view.

![Top view, black mask with lead (HASL) pads](docs/images/top-view.png)

![3D view](docs/images/3d-view.png)

![Both sides with green mask and gold (ENIG) pads](docs/images/both-sides-green-gold.png)

**Run it:** download `GerberViewer.exe` from [Releases](../../releases) (self-contained, no install or .NET runtime needed). Open a Gerber `.zip`, a folder, or a set of files, or drag them onto the window.

## Controls
- **Soldermask, silkscreen, board (substrate)** colours: presets plus a *Custom* swatch (Windows colour picker).
- **Pad finish:** Gold (ENIG) or Lead (HASL).
- **Board thickness** for the 3D view: 1.6 mm default, 0.4 to 3.2 mm on the slider, any value in the box.
- 2D views: scroll to zoom, drag to pan, double-click to fit. 3D: left-drag rotates, right-drag pans (the point you grab stays under the mouse), scroll zooms; Top / Bottom / Edge / Reset buttons.
- **Save image...** exports the current view as PNG. Settings are remembered in `%APPDATA%\GerberViewer\settings.json`.

## What it reads
- RS-274X Gerber: standard apertures (C/R/O/P), aperture macros, regions, arcs (G74/G75), clear polarity, step-and-repeat.
- Excellon drills: holes, G85 slots, routed slots; plated vs non-plated by file name / `TYPE=NON_PLATED`.
- Layers are found by X2 attributes, Protel extensions (`.GTL .GBL .GTS .GBS .GTO .GBO .GKO .GM1`...) or KiCad-style names. Inner layers and paste are ignored.
- The board shape comes from the outline layer (cut-outs supported); without one, the copper extents are used.

## Build from source
Requires the .NET 9 SDK.

```powershell
cd src\GerberViewer
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o ..\..\dist
```

Headless render (used for testing): `GerberViewer.exe --render <zip> <outdir> [--mask RRGGBB] [--silk RRGGBB] [--substrate RRGGBB] [--finish enig|hasl] [--thickness 1.6]` writes top/bottom/3D PNGs and a report.

## Code layout
- `Gerber/` parsers (Gerber, aperture macros, Excellon) and layer detection / outline building.
- `Render/` rasterising layers to masks, colour compositing, the 3D model and camera, PNG export.
- `UI/` zoom/pan image view and colour swatches; `MainWindow` ties it together.
