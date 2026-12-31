# Development

How Landform Brush is built, how it works, how fast it is and what has been tested.

## Build

**From the source**, on Windows with Rhino 8 and the .NET 10 SDK. This runs the tests and builds the package into `dist\`; `-Install` puts it
into Rhino:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Install
```

## Source

| Folder | Holds |
|---|---|
| `src/LandformBrush.Core` | Ground, brushes, edges, contours and undo, free of Rhino types |
| `src/LandformBrush.Rhino` | The plugin: command, bar, display and storage in the document |
| `icon` | The icon: a contour model cut by a flowing wall, in the colors of a wall's top and foot. `icon.svg` is the source |
| `tests/LandformBrush.Core.Tests` | Tests of the core: `dotnet test tests/LandformBrush.Core.Tests` |

## How the edge works

The ground keeps one height per grid node. Where a fixed curve crosses the grid, only the crossed cells are split, exactly along
the curve, and every point of the curve gets two heights, one from the ground on each side. The wall face joins them, so a wall is
as tall as the difference in height, and it fades to nothing at an open end. A brush measures distance along connected ground, so it
passes a wall only around its end. Tests check all of this on an S-curve wall and a curved platform.

The brushes move one soft ground. Platforms and shaped walls are worked out over it, so taking a line away gives it back. A leaning wall
shifts the ground behind it sideways, which keeps one height per node. Between two
parts of a bent wall that lean towards each other, the ground is pressed together evenly, and the lean stops while a quarter of the room is
left. The foot of a wall is kept as its first course and how far each point was pulled since, so a point can be taken away again. All of this is saved in the document with the ground mesh.

## Performance

Measured on 2026-12-26 with a Ryzen 7 5800X, an RTX 3070 and Rhino 8.38, on a 60 Hz screen, in a 2163 × 813 pixel Shaded view.
The ground has 1,152,000 cells of 3 in, the Fine detail. Times are in milliseconds, median and 95th percentile over 60 frames.
The strokes are replayed straight through the brush and display code. Live use adds the delay of the mouse itself and up to about
15 ms until the brush's timer picks the movement up; that total has not been measured.

| Stroke | Brush, mesh and contours | Drawing calls | Whole frame on screen |
|---|---|---|---|
| Raise, 20 ft brush | 2.7 / 5.0 | 5.8 / 7.6 | 16.7 / 21.4 |
| Raise, 40 ft | 2.3 / 3.3 | 7.9 / 9.8 | 16.7 / 17.7 |
| Raise, 80 ft | 5.0 / 6.1 | 13.7 / 15.4 | 23.3 / 26.3 |
| Raise, 120 ft | 8.5 / 10.2 | 20.9 / 22.2 | 34.5 / 36.3 |
| Level, 20 ft | 3.3 / 4.6 | 6.8 / 7.7 | 16.7 / 17.8 |
| Level, 40 ft | 3.0 / 3.8 | 7.7 / 9.2 | 16.7 / 24.2 |
| Level, 80 ft | 5.6 / 7.8 | 12.7 / 16.4 | 24.2 / 33.5 |
| Level, 120 ft | 9.8 / 12.0 | 20.4 / 22.5 | 35.4 / 38.3 |
| Smooth, 20 ft | 2.1 / 2.9 | 6.1 / 7.3 | 16.7 / 17.5 |
| Smooth, 40 ft | 2.9 / 3.6 | 7.7 / 9.0 | 16.7 / 17.5 |
| Smooth, 80 ft | 5.6 / 6.4 | 13.4 / 14.7 | 23.9 / 26.8 |
| Smooth, 120 ft | 10.1 / 11.0 | 19.3 / 21.5 | 34.2 / 37.0 |

A 60 Hz screen shows a frame every 16.7 ms, so that is the best possible figure in the last column.

| Target | Result |
|---|---|
| One million cells | Met: 1,152,000 |
| Under 16 ms from mouse move to redrawn ground | The work fits up to 40 ft: about 11 ms, then the wait for the screen. The full delay from the mouse is unmeasured. Over the target at 80 ft, at about 19 ms, and at 120 ft, at about 30 ms |
| Work in proportion to the brush | Met: only the touched tiles are computed and sent to the graphics card |
| Undo in one frame, storing only the change | Partly met: 12 to 30 ms of work, 43 to 80 ms until it is on screen. Only changed blocks are stored |
| Fewer cells on a slower machine | Built in: **Detail** aims for about 1.2 million, 300,000 or 75,000 cells, and Auto picks one by timing a test frame. It has not run on a slow machine |

Lines, measured in the core library on the same ground, without drawing, as medians in milliseconds: fixing a curve about 115,
dragging a wall point 6, lifting a platform 7, and brushing beside a shaped wall 8 with a 40 ft brush and 12 with an 80 ft brush. The
first drag of a wall waits up to 310 when it starts at once; the measuring it waits for begins when the wall is selected.

Version 0.7.2 against 0.7.1, measured on 2026-12-31 on the same computer, with 1,152,000 cells in a 1600 × 900 view. Milliseconds, medians
of a few repeats unless marked as a first time; expect them to vary by a third from run to run.

| What | 0.7.1 | 0.7.2 |
|---|---|---|
| Slope colors shown for the first time: painting their texture | 6,400 | 8 |
| Loose soil limit changed, until it is on screen | 6,500 | 25 to 50 |
| Natural colors, painted the first time a ground is drawn | 2,600 | 23 |
| New ground, computed: the first one, and later ones | 360 to 415, 330 | 160 to 185, 75 |
| Stored ground read again | 210 | 65 |
| Point of a wall dragged: work, and until it is on screen | 37, 90 | 11, 33 |
| Top of a wall leaned: the same | 26, 68 | 12, 33 |
| Platform lifted beside a wall: the same | 29, 74 | 21, 50 |
| A curve fixed as a wall, until it is on screen | 230 | 165 to 200 |
| Ground stored again | 290 | 205 to 245 |

A single platform tilted or lifted, and strokes that move earth under a brush of 80 ft and more, take about as long as before on screen. Most of such a frame
is Rhino sending changed tiles to the graphics card, about 0.6 ms for each tile of 128 × 128 cells in every mesh format tried, so only
fewer tiles would help. Tiles that a stroke touches without changing them are no longer sent. For the first seconds after the plugin loads,
the work takes two to five times as long, until .NET has compiled it at full speed.

To repeat the measurement of the strokes, run `LandformBrushMeasure`. The report goes to `%TEMP%\landform-brush-timing.txt`.

## Tested and untested

Tried in Rhino 8.38 for Windows with real mouse and keyboard input:

- Raise, dig, Level, size and strength by key, strength by slider, undo and redo by key and button, finishing with Enter, Esc and Done,
  Rhino's undo of a whole session, and saving, reopening and brushing on. A saved file is about 28 MB at Fine and 12 MB at Medium, and
  saving at Fine takes about 6 seconds.
- Smooth over mounds and the edge of a pad with one undo step, and Feather by slider and by key, at 0, 40 and 100 (version 0.3).
- Line (version 0.4): fixing by click and from a selected curve, refusing a crossing curve, lifting and tilting a platform, raising and
  leaning a wall in the Perspective and Top views, adding and releasing points, an exact elevation, taking a wall away, brushing beside a
  wall and a platform, undo and redo, a change of Detail, saving, reopening and going on, and a platform that follows its moved curve.
  A curved wall with a rolling top and a twisting face took ten drags or so.
  Also a rectangle and a curve drawn by hand in the Top view with Project on, fixed into an existing mesh in a meter document.
  A wall made only by the brush, piling on one side and cutting on the other, then shaped by a point. A platform and a line that runs off
  the site on a mesh with a curved outline and a hole, reopened with its outline unchanged.
- Version 0.5: dragging the foot of a wall in the Top and Perspective views, one that stops short of another line, and one on a locked layer;
  one Rhino undo and redo of ground and curve together; the foot still in place after saving and reopening; a platform tilted from above;
  brushing with four views open; a site with a curved outline and a hole; an exact size typed in the command line, and the Size slider; digging with
  Shift and its blue in the section;
  a ground saved by version 0.4.
- Version 0.5.2, driven by a script in Rhino in place of the mouse: pulling the foot of a wall with earth brushed against it outward, into the
  earth and in at its end, and moving its whole curve, each with undo.
- Version 0.6, driven by a script in Rhino that sends mouse and key messages to the window, in a millimeter document: drawing a wall and a
  platform in the Perspective view and a wall in Top; ending with Enter, a double-click, Done and a change of tool; taking back points; Esc; a drag as
  a straight line; a curve that crosses another; undo and redo of a drawn wall; a change of Detail before finishing; the drawn curves in the
  document; adding a point to the top of a wall, and to its foot in the Perspective and Top views, with a drag, undo, redo, Delete, a locked curve
  and reopening in the same session; Rhino's Polyline started with Line in hand and the return after it; a selected curve that rises and falls.
- Version 0.6, by the same script: a wall and a platform with straight sides and rounded corners; the radius changed on a selected line, with undo;
  a corner added, pulled and deleted; a pulled point on the foot deleted, which brings the first curve back, with undo; the lean of a wall in
  hairpins with a radius of 4 and 12 ft, which stops at three quarters of the radius with its note and leaves no hole in the ground. Known
  gap, measured in the core library: when one arm of a narrow hairpin leans strongly across the other, near its open end, some of the ground
  between and past the arms still overlaps. At worst it was 44 sq ft, with a lean of 18 ft across a gap of 24.
- Version 0.6, by the same script: the point over a corner raised in Perspective, made smooth and sharp, with undo; a corner of the foot pulled in the
  Top view on a flat and on a raised wall; contours across upright and leaning walls, on screen, in the document and after reopening.
- Version 0.7, driven by scripts in Rhino: slope colors on natural ground, heaps, a clean edge and a platform, in the Perspective view and from
  above; a stroke with its steepest slope; another limit for loose soil; an exact slope for a platform, with undo; and `SlopeColors`, `LooseSoilPercent`,
  `Slope` and `Elevation` typed in the command line, with the mesh in the document at 8.333%. The search for the steepest earth takes 0.4 ms under a 160 ft brush.
- Version 0.7.1: typing a slope or an elevation beside a platform, run in Rhino against the real command loop. Mouse clicks came as window messages, and keys were
  handed to the key hook directly: a minus sign, a ratio, Backspace, Enter held down, Esc, a click elsewhere, and key 5. A real keyboard, and the Mac, where the
  command line asks for the number instead, have not been tried.
- Version 0.7.2, by script in Rhino: heights, vertices, normals, tones, contours, walls, the stored objects and the textures compared with 0.7.1 after
  strokes, a wall and a platform fixed, moved and leaned, undo, redo, storing and reopening. All the same to the last bit; only the shade while
  the button is down differs, which is now worked out at every node.
- Gentler and flat slopes, every Detail level before the first stroke, and a change of Detail after one.
- An existing mesh, a trimmed surface with a curved outline, 2 ft contour curves, and a mesh at survey coordinates near
  900,000 ft, each brushed, and all but the plain mesh saved, reopened and brushed on. Rhino's undo brings the original back.
  All were made by a formula. The surface was read to within 0.02 ft everywhere. The ground from the contours was within 0.01 ft
  at the median and 0.7 ft at worst, on a summit between two contours.
- An existing surface in a meter document. Sizes and contours stay in feet.
- A millimeter document opens the same slope at its true size, and contours stay at 1 ft (version 0.1).

Untested:

- A real survey with gaps, stray curves and noise. One studio site model has been read and brushed.
- Orbiting and zooming by drag while the command runs, and Esc in the middle of a drag.
- Opening a ground saved by a version before 0.4.
- Rhino 8 versions older than 8.38.
- Rhino 9. The source of 0.6.0 compiles unchanged against RhinoCommon 9.2 and .NET 10, without errors or warnings; the published package has not been run there.
- Rhino for Mac. The key hook in `BrushKeys.cs` is for Windows only. From reading the code, Esc with Line in hand ends the whole command on a Mac.
- A student laptop, a pen, a high-resolution screen, and other plugins running at the same time.

## Release

1. Raise the version in `Directory.Build.props` and `manifest.yml`. A published version can never be replaced, only hidden with `Yak.exe yank`.
2. Run `build.ps1 -Install` and try the plugin in Rhino.
3. Publish, signed in with the Rhino account that owns the package (`Yak.exe login`):

```powershell
& "C:\Program Files\Rhino 8\System\Yak.exe" push dist\landform-brush-<version>-rh8_0-win.yak
```

For the Mac, `build.ps1 -Platform mac` packs the same plugin into `dist\landform-brush-<version>-rh8_0-mac.yak`, with a note in its description that
it is untested there. One version holds a package for each platform, so push both under the same number. Each build empties `dist\`, so push the
Windows package before building the one for the Mac. The Package Manager kept the description of the package pushed first, so the note did not show
for 0.6.0; the README and the project page carry it.
