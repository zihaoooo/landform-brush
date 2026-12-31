<img src="icon/icon.png" width="72" alt="">

# Landform Brush

Shape landform in Rhino 8 with a brush. Drag to pile earth up, dig it out, level it or smooth it, and the contours redraw while you drag.
Draw a curve on the ground and it becomes a retaining wall or a platform that you can go on shaping. Start from a plain slope or from your own site.

![A curved wall on the slope, with its top and foot lines, the live section and the line A to A′ where it is cut](docs/wall.jpg)

**[See it move, and learn it in seven short clips](https://zihaozhang.cc/tools/landform-brush/)**

Free for students, teachers and firms, on paid projects too. By [Zihao Zhang](https://zihaozhang.cc), associate professor of landscape
architecture at the City College of New York.

## Install

You need Rhino 8. The plugin is made and tested on Windows; for a Mac, read the note below.

Type `PackageManager`, search for `landform`, choose **landform-brush** and click **Install**. Then restart Rhino.
Updates and removal are in the same window.

**Mac:** the Mac package is still version 0.6.0, without the slope tools below. Someone wished for a Mac version, so it is the Windows version with the Mac door unlocked, and nothing else changed.
We have no Mac to test it on and, honestly, we are a little lazy, so there is no promise that it works. Save your file first. The keyboard
shortcuts are Windows only: use the bar and the options on the command line, `Undo` and `Delete` among them. If you try it, tell us how it
went in the [issues](https://github.com/zihaoooo/landform-brush/issues).

## First stroke

1. Open Rhino with a new, empty document.
2. Type `LandformBrush` and press Enter. A 300 × 240 ft slope appears, rising 1 in 3, with contours every foot.
3. Drag on the slope.

Until the first stroke, a second row of buttons sets up the ground: how steep the slope is, down to flat, how fine the ground is,
and **Use existing landform**. The command line also takes an exact slope in percent, and the length and width in feet.

While you brush, every fifth contour carries its elevation at the edge of the site.
Steeper earth is warmer in color, paving is pale gray, and hollows are shaded. The **section** in the corner is cut through the brush, or
across the selected wall, at true scale: the dashed line is the ground before the stroke, orange is fill and blue is cut.
The line on the ground from **A** to **A′** shows in every view where it is cut, and the pointers show which way it looks.

## How steep is it?

Click **Slope colors** in the lower left corner, or press 5, and the ground shows its slope in bands: up to 1:20, 1:12, 1:4, 1:3, 1:2 and 1:1.5. Red is
steeper than loose soil holds. The brush never stops you: red earth asks for planting, compaction, reinforcement or a wall. While you drag,
the label beside the brush gives the steepest earth inside the ring, and says when it is too steep for loose soil.

The limit starts at 1:1.5, about 34°, which [OSHA](https://www.osha.gov/laws-regs/regulations/standardnumber/1926/1926SubpartPAppB) allows for temporary
excavations up to 20 ft deep in its weakest class of soil. It is a rule of thumb for design. Real soil depends on its grain, moisture and compaction, so set your own
with `LooseSoilPercent` in the command line while the colors are on, and leave the safety of a real slope to an engineer.

**For a ramp at an exact slope**, draw a platform and click it. Its slope and elevation appear beside the pointer. Click **Slope**, type `8.33` or `1:12`, and press Enter.
Above zero the ramp rises along its length towards the end where the hill is higher; a minus sign turns it around. On even ground, above zero rises to
the right in Top view, or towards the top when the platform runs straight up the page. The arrow marked UP shows the way while you type. The ramp turns about its middle, and one that you tilted by hand
stays on the line you tilted it along.

## Walls and platforms

1. Click **Line**, then click on the ground, in any view. Every click sets a control point, as in Rhino's `Curve` command, and the curve lies
   on the ground as you go. Two points make a straight line.
2. Press Enter or double-click to end it as a wall. Click the first point again to close it into a platform.

Ctrl+Z takes back the last point, and Esc drops the curve. The curve goes into the document with the ground, on the current layer. While a line is
selected, the first click on empty ground lets it go and the next one draws.

**For straight sides**, choose **Straight** in the bar and click the corners. **Corner** rounds them, up to a radius of 60 ft, and all the way
left keeps them sharp. The same slider rounds a straight line that is already drawn, when you select it. Where a side is too short for the
radius, its corners are rounded less. The command line takes an exact radius.

**To use a curve you already have**, from a plan or drawn with Rhino's own tools, click **Line** and click the curve: it shows
in blue on the ground. Or select it first and run the command. It may be flat or drawn over the surface; only its plan counts. When you start a
Rhino curve tool while Line is in hand, the brush makes way for it and comes back when the curve is done.

A **closed curve becomes a platform**, level at the average height of the ground inside it. Drag its middle point to lift it, or one of its
four end points to tilt it about the opposite end. Brushes leave the platform as it is.

An **open curve becomes a breakline**. Pile earth on one side with a brush and a wall appears, as tall as the difference in height. Or shape
the wall itself: click it, and its two lines appear, the orange top and the teal foot. Drag the points on either.

| To | Do |
|---|---|
| Move the wall in plan | Drag a square on its foot. On a wall with straight sides the squares are its ends and corners. The wall keeps its elevations, the earth against it comes along, and your curve in the document moves along when you finish |
| Raise or lower the top | Drag a round point on the top up or down, in Perspective. The earth behind follows |
| Turn the top sharply or smoothly | Click a point on the top, then **Sharp** or **Smooth** in the bar. Until you choose, the top follows the foot: straight between its points over straight sides, sharp or rounded over a corner like the corner itself, and smooth over a curve |
| Lean the wall back | Drag a point back from the foot, up to 20 ft. In the Top view every drag leans. In a tight bend the wall leans to about three quarters of the radius of the bend, and a note says so |
| Add a point | Click the selected wall between two points: its orange top for a point that shapes the height, its teal foot for one that bends the wall in plan, or a corner on a straight side. The top gets a point over every corner, which goes where the corner goes. A point shows under the pointer where it will go. Zoom in when the points stand close together. Where the two lines lie on each other, a click in the Top view goes to the foot, and in any other view to the top. The same holds for two points on each other |
| Let a point go | Click it, then **Let go** in the bar or Delete. It follows the earth again. A point you added is taken away. On the foot, the wall goes back to the line that its other points make |
| Shape another line | Click it. Click empty ground or press Esc to select nothing |
| Lift or tilt a platform in the Top view | Drag its points up the screen. **Level it** in the bar takes the tilt away |
| Take a line out of the ground | Select it and click **Remove** in the bar. The ground under it comes back, and a curve that was in the document stays there |
| Type an exact elevation | Click a platform, then **Elevation** beside it. For a point on a wall, use **Elevation** in the command line |
| Type an exact slope | Click a platform, then **Slope** beside it: `8.33`, `1:12`, or `-5` to rise the other way |
| Redraw a line | Finish, edit the curve in Rhino, and run `LandformBrush` again |

Limits: lines may not touch or cross each other or themselves. A curve or a drag that cannot be used turns red, and a red
note under the bar says why. The foot of a wall stays put while its curve or layer is locked. The outline of
a platform is vertical. Walls lean back, never forward. Inside a tight bend the earth behind the two arms of the wall meets in a visible fold, with no
step in it. Undo works for every step.

## An existing landform

Select a mesh, surfaces or contour curves and run `LandformBrush`, or click **Use existing landform** and pick them. The original
is hidden when you finish, never changed; Rhino's `Show` brings it back.

- The ground keeps the outline of the original, in steps of one cell, and its place in the document, survey coordinates included.
- Contour curves must sit at their elevations. Summits, hollows and saddles between them are rounded, and stay short of the next contour.
- The ground has one height per spot, so an overhang is read as its upper surface.
- A tall landform gets wider contours: 1 ft up to 150 contours, then 2, 5 or 10 ft and so on.

## Controls

| To | Do |
|---|---|
| Pick a tool | Click it in the bar, or press 1 for Raise, 2 for Level, 3 for Smooth, 4 for Line. A line under the bar says what the tool does |
| Pile earth up | Drag. Earth keeps rising while the button is down, so a slow drag or a pause piles more |
| Dig | Hold Shift and drag |
| Level | Click **Level** in the bar. Press on the ground to pick its elevation, then drag to spread it |
| Smooth | Click **Smooth** and drag over humps and hollows. A wider brush evens out wider ones |
| Change the brush size | `[` and `]`, or drag **Size** in the bar. For an exact width, type `Size=42` |
| Change the strength, 1 to 10 | `-` and `=`, or drag **Strength** in the bar. It sets how fast earth rises, and how quickly Level reaches its elevation: at 10 at once, lower more gently |
| Change the feather, 0 to 100 | Shift+`[` and Shift+`]`, or drag **Feather** in the bar. At 0 the brush ends in a clean edge, at 100 it fades out slowly. Raise, Level and Smooth each keep their own. The thin inner ring marks the part that works at full strength |
| Make the ground lighter or finer | **Detail**: Auto, Fine, Medium or Light, in the bar before the first stroke and in the command line at any time. Changing it after a stroke keeps the ground and clears the undo steps |
| Color the ground by its slope | **Slope colors** in the lower left corner, or press 5 |
| Undo or redo a stroke | Ctrl+Z, Ctrl+Y, or the bar. While a curve is being drawn, Ctrl+Z takes back its last point |
| Move the view | Rhino's own mouse controls: right-drag to orbit, wheel to zoom. A right-click without a drag should act as Enter and finish; run the command again to go on |
| Call off a drag or a curve being drawn, or let go of a line | Esc |
| Finish | Enter, **Done**, or Esc when nothing is held. All three keep the work. While a curve is being drawn, Enter ends the curve |

The ring shows the brush on the ground at its real size, with its width and the elevation under the pointer. The figure beside
it is 5 ft 8 in tall.

Finishing puts the ground mesh, the walls and the contour curves into the document on the `Landform` layers. Contours run across the faces of the walls
too: on an upright wall they lie on each other in plan. Every fifth contour is heavier. Save the
`.3dm` as usual, and run `LandformBrush` again to go on brushing the same ground. Outside the command, Rhino's own undo takes back
everything since the command started as one step.

## Good to know

- What changed in each version is on the [releases page](https://github.com/zihaoooo/landform-brush/releases).
- Version 0.7 is young. It has been tried in Rhino 8.38 for Windows on one computer. Save your file before a long session, and please report what goes wrong in the
  [issues](https://github.com/zihaoooo/landform-brush/issues).
- Sizes, elevations and contours are in feet, in a document of any unit.
- A landform saved at the finest detail makes a file of about 28 MB.
- The plugin runs offline, with no account.

## License

The source is available under the [MIT License with the Commons Clause](LICENSE). In short, and with the license text deciding:

- Use it for free, for study, teaching and paid design work.
- Change it and share your version for free, with the license and the credit kept.
- Selling the plugin, or a product or service that is mostly this plugin, needs an agreement with Zihao Zhang.

## Support

If the brush saves you an afternoon, you can [buy me a coffee](https://ko-fi.com/zihaozhang).

## Contributing

Bug reports and ideas are welcome in the issues. [docs/development.md](docs/development.md) explains how the plugin works, how to build it and what has been
tested. By sending a change you agree that Zihao Zhang may publish and license it as part of Landform Brush.
