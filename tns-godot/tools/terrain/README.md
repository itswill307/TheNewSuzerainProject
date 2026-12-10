# Terrain tools

If you're new to this, read `../../docs/terrain.md` first. It explains the whole process from
start to finish, and this file will make a lot more sense afterwards.

Everything in this folder exists to turn raw elevation and satellite data into the terrain the
game draws, and to let mods change that terrain. The main piece is a small command-line program
that needs nothing but the .NET 10 SDK (its zlib compresses tiles about 2.7 times faster than .NET 8's; the game itself stays on .NET 8).

Run it from this folder:

```
dotnet run -c Release --project TerrainTool -- <command>
```

Baking and the scripts here (`*.ps1`, run with `powershell -ExecutionPolicy Bypass -File
script.ps1`) are meant for Windows, and many of them need GDAL in `C:\Program Files\GDAL`.

| Command | What it does |
| --- | --- |
| `bake <recipe.json> [--clean] [--output folder]` | Builds a height pack from the sources listed in a recipe |
| `map <pack folder> <out.png>` | Draws a world map showing how much detail is stored at each place, for any kind of pack |
| `decisions <pack folder> <out.png>` | Draws, level by level, how much each tile changed the picture compared with the tile above it, measured against its limit (read from the pack's `decisions.csv`) |
| `plan <pack folder> <recipe.json> [--map out.png]` | Predicts what pack a recipe's detail settings would produce, without actually baking it |
| `info <file.tif \| tile.tnsh \| pack folder>` | Describes an elevation file, a single tile, or a whole pack |
| `height <pack folder> <lat> <lon>` | Prints the ground height a pack gives at a place |
| `export <pack folder> <out.tif> <west> <south> <east> <north>` | Saves a region as a height image you can look at or edit |
| `rugged <pack folder> <out.txt> [--squares 2000]` | Lists the steepest 1° squares, the ones that deserve sharper data |
| `surface <surface recipe.json> [--region w,s,e,n] [--update w,s,e,n]` | Paints the ground: builds the land cover, colour, water and detail packs. `--update` rebakes just one area of the existing packs |
| `preview <data folder> <out.png> <west> <south> <east> <north>` | Draws a region from the surface packs, lit the way the game lights it |
| `bland <surface recipe> <data folder> <out.csv> [--sharp folder] [--patches 3] [--detail-level 6]` | Scores every 1° square of land for how bland it looks up close, and what data would help |
| `blandmap <survey.csv> <out.png> [--min-patches 2] [--list out.csv]` | Draws that survey as a world map. `--list` writes out the squares the 500 m picture fixes |
| `s2rank <surface recipe> <bluemarble_500m> <sentinel2_squares> <out.csv> [--hyde folder]` | Scores every 1° square of land for how much light and dark its ground has within each kind at about level 7, predicted from Blue Marble 500 m, and measured from Sentinel-2 where the square is on disk. Used to choose which Sentinel-2 squares to download (`lists/s2_squares.csv`, `download_s2_squares.ps1`) |
| `s2detail <surface recipe> <sentinel2_squares> <out folder> [--threads N]` | Turns the downloaded Sentinel-2 squares into the finer light and dark within each kind of ground: one grey `CODE_r.tif` per square (128 + 64 log2 of each pixel's brightness over its own kind's mean within about 2 km) and `squares.csv`, for a surface recipe's `detailFineImages` and `detailFineSquares`. Squares join their neighbours on disk; towards a square not on disk the ratio fades out over 4 km |
| `s2mid <surface recipe> <sentinel2_squares> <out folder> [--region w,s,e,n;...] [--radius px] [--threads N] [--across-kinds]` | The mid-range light and dark (about 1 to 12 km), for a surface recipe's `detailMidImages`. Per square, Sentinel-2's brightness over its own kind's mean within the radius (81 px, about 12 km), each averaged over a level 6 footprint of the same kind, divided by the same for the detail picture. `CODE_r.tif` holds this as 128 + 64 log2 (0 for no data); `CODE_g.tif` holds how much of it to use (0-255): it fades toward squares the run does not write, and where little of a footprint is land. Water, snow and unknown ground are left out. With `--across-kinds` (as `modern_timeless` uses) all land is one kind, so the thin woods along streams keep the valleys. Also writes `stats.csv`: each square's spread of both, and how well they agree |
| `groundtex <samples folder> <out folder> [--blur-m 500] [--pixel-m 43] [--soften 2.5] [--pick kind=sample,...]` | Makes the close-up ground textures from satellite samples (normally run by `make_ground_textures.ps1`) |
| `samplepick <worldcover folder> <sites.csv> <out.csv> [--size-km 88]` | Finds the plainest square of each kind of ground near each sample place, for the ground texture samples |
| `era <era recipe.json> [--region w,s,e,n] [--from towns\|farmland] [--no-towns] [--no-farmland]` | Makes the edited land cover of another year (1946): lakes refilled, reservoirs drained, towns shrunk, farmland turned back. See "The 1946 map" |
| `covermap <worldcover> <edits> <w,s,e,n> <out.png>` | Draws the land cover of a box, WorldCover beside the edited copy, with a grid every 0.1° |
| `eramap`, `erastats`, `forestpatches` | A world map of changes, a table for each square, and a list of forest patches in old farmland, for checking the edits |
| `picture <surface recipe> <w,s,e,n> <out.png> [--sharp] [--contrast N] [--patched] [--export] [--highpass KM [--forest]]` | Crops the raw colour picture (2 km, or 500 m with `--sharp`), to tell what is in the source from what a bake made. `--patched` lays the picture patches over it, `--export` writes the pixels out as a patch to edit, and `--highpass` shows only light and dark against the average over KM km (with `--forest`, forest only), to find seams (see "Fixing the colour picture by hand") |
| `seam <surface recipe> <lon,lat;lon,lat> [--trace] [--profile] [--patched] [--kind K]` or `seam <surface recipe> --scan <w,s,e,n> [--kind K]` | Finds the seams between Blue Marble's satellite passes: snaps a rough line to the seam near it, follows it, or looks for seams all over a box |
| `band <surface recipe> <name> <lon,lat;lon,lat;...> [--kind K] [--share F] [--seam <lon,lat;...>] [--line-width N]` | Makes a picture patch that evens out a strip of the 500 m picture to match the land round it (forest unless `--kind` names another kind, such as `bare`) |
| `deblock <surface recipe> <name> <w,s,e,n>`, `deblock <surface recipe> --scan <w,s,e,n> [--cell 0.5] [--min 2.0] [--csv out.csv] [--except <patch>]` or `deblock <surface recipe> --phases <w,s,e,n>` | Makes a picture patch `deblock_<name>` that smooths out the 8 by 8 pixel compression squares of the 500 m picture in a box, with forest texture borrowed from nearby. `--scan` scores how blocky each cell of a box is and how many of its blocks are an odd colour (`--except` leaves a patch out), and `--phases` prints the step between pixels at each place in the 8-pixel grid (see "Smoothing out compression squares") |
| `compare <pack> <pack>` | Shows how two packs differ, tile by tile, which is handy for checking a rebake: heights, or cover, colour, water or detail, level by level |
| `selftest` | Checks the tool's own reading and writing code |

## How terrain is stored

A **terrain pack** is just a folder of tile files:

```
<pack>/pack.json          what the pack is and how it was baked
<pack>/<level>/<x>/<y>.tnsh
```

- The world is cut into square tiles by latitude and longitude. Level 0 is two tiles, the western
  and eastern hemispheres, and each level down splits every tile into four, doubling the detail.
- Every tile is a grid of 257 by 257 heights in metres. North to south, that's one height every
  611 m at level 7, 305 m at level 8 and 153 m at level 9.
- A finer tile is only stored where it would visibly change the picture (see the next section),
  or where a tile below it is stored. Everywhere else it's left out, and the game draws that area
  from the coarser tile above. That's how the mountains stay sharp without paying to store the
  whole world in detail.
- The file layout is written up at the top of `src/Core/Terrain/HeightTile.cs`.

`docs/detail_maps` has two maps for each pack (heights, land cover, distant colour, water and
detail):

| Map | What it shows | How to make it |
| --- | --- | --- |
| `<pack>.png` | The result: the deepest tile stored at each place | `terrain map ../../data/base/water ../../docs/detail_maps/water.png` |
| `<pack>_decisions.png` | The reasoning: one world map per level, with each tile coloured by how much it changed the picture compared with the tile above, divided by its limit | `terrain decisions ../../data/base/water ../../docs/detail_maps/water_decisions.png` |

Every bake writes a `decisions.csv` into each pack it makes. There's one row for every tile it
looked at, whether it kept it or not. Each row has the measured change (how many square km of
ground would look different without the tile), the limit it was compared with, whether it was
kept, and why: `m` means the measurement decided, `b` means a finer tile below it was kept, `f`
means it's always stored, and `c` means it was capped by a detail area. An `--update` bake only
rewrites the rows it decided again. The game never reads this file, so leave it out of a release.

How to read a decisions map: the colour is the measured change divided by the limit, on a smooth
log scale from 1% up to 100 times, with a break at the limit itself. Blue tiles were under the
limit and left out (dark blue is far under, light blue just under), unless they're striped, which
means they were kept for some other reason. Yellow, orange and red tiles were over the limit and
kept (yellow just over, red far over). Light blue and yellow are the borderline cases that a small
change in the setting would flip. At any place, the deepest level that's warm-coloured or striped
is the level the `<pack>.png` map shows there.

### What each pack measures

Every pack asks the same question about each tile, T. If T were left out, the game would draw its
ground from the tile above, P (its parent, which covers the same ground with half the detail). So
how much ground would then look different? That much ground is the tile's **measured change**, C,
in square kilometres. T is kept when C is over the pack's limit, or when something else keeps it.

For each of T's 257 by 257 points i, the tool reads P's value at the same spot the way the game
would draw it. For heights, colour, water and detail, that means blending between P's nearest
points; for land cover, it means drawing P kind by kind, with the nearest kinds voting. Each point
covers this much ground:

$$A_i = \left(\frac{S}{256} \times 111.2\ \text{km}\right)^2 \cos\varphi_i$$

where S is the tile's size in degrees and φᵢ is the point's latitude. A point counts towards C
when it differs by more than the pack's tolerance. In the formulas below, [ ] is 1 when what's
inside it is true and 0 when it isn't.

| Level | Tile size | Tile area at 45° | One point at 45° |
| --- | --- | --- | --- |
| 4 | 11.25° | 1,106,000 km² | 16.9 km² |
| 5 | 5.6° | 276,600 km² | 4.2 km² |
| 6 | 2.8° | 69,100 km² | 1.05 km² |
| 7 | 1.4° | 17,300 km² | 0.26 km² |
| 8 | 0.7° | 4,320 km² | 0.066 km² |
| 9 | 0.35° | 1,080 km² | 0.016 km² |

**Heights (`terrain`): ground whose slope changes.** The slope, g, is worked out the same way the
shader does it: the height difference between the points on either side, divided by the distance
between them, east to west and north to south. P's slope is taken over P's own point spacing. Here
C counts points rather than adding up their areas, which comes to the same thing within one tile,
since a tile is nearly the same size everywhere inside it:

$$C = \frac{\#\{\, i : \lVert g_T(i) - g_P(i) \rVert > 0.06 \,\}}{257^2} \times A_T \qquad \text{kept if } C > 800\ \text{km}^2$$

- *Tolerance 0.06 (`detailSlope`)*: a change in slope of 6 m in every 100 m. The shading makes
  slopes three times steeper and is drawn at half strength (`ReliefStrength` 0.5), so that changes
  how bright a slope looks on screen by up to about 9%, which your eye notices on a hillside.
- *Limit 800 km² (`detailAreaKm2`)*: that's 5% of a level 7 tile, 19% of a level 8 tile and 74% of
  a level 9 tile. Because the area is fixed, it gets harder to reach at each finer level, so the
  finest tiles are only kept where the slopes change across most of the tile: real mountain
  country.
- *Why these numbers*: they were chosen on 2026-11-13 to cut storage without any visible loss.
  `terrain plan` predicted the pack for several settings: 0.06 / 800 gave 714 MB, down from 1.7 GB
  if you keep everything; 0.06 / 1200 gave 460 MB with almost nothing left at level 9; and
  0.08 / 300 gave 1 GB. The `--detail-compare` screenshots showed the mountains with and without
  the finest levels side by side. 0.06 / 800 was the balance that was picked: most of the mountain detail
  for under half the size. The `keepSquares` list (dunes and rocky plateaus) overrides it, which is
  why most of the level 9 tiles on the map are striped.

**Land cover (`cover`): ground drawn as a different kind of land.** k_T(i) is the kind of ground at
the point, and K_P(i) is the kind the game would draw there from P. Water points don't count,
because the water pack draws the coast:

$$C = \sum_i A_i \,\big[\, k_T(i) \neq K_P(i) \,\big] \qquad \text{kept if } C > 20\ \text{km}^2$$

- *Limit 20 km² (`coverAreaKm2`)*: that's 0.5% of a level 8 tile and 1.9% of a level 9 tile, or
  about 1,200 points at level 9. Picture a patch of forest or snow about 4.5 km across being drawn
  wrong.
- *Why*: land cover is what you see up close, so the limit is small. It was set when the land
  cover pack was first built, as a judgement call. It was tested on 2026-11-18 (below), and twice
  the limit already starts thinning out small clearings in forests. Level 7, the first land cover
  level, is kept wherever there's any land at all, so the sharp close-up drawing exists
  everywhere; that's why the Sahara and Antarctica are striped at level 7.

**Distant colour (`surface`): ground whose blended colour changes.** c is the land colour (red,
green and blue, from 0 to 1 in linear light), compared as square roots, which is close to how
different colours actually look to the eye. t is the sea's tone. Only points that are at least a
quarter land count for colour, and only points at least a quarter water count for tone:

$$C = \sum_i A_i \,\Big[\, \max_{c \in \{r,g,b\}} \big|\sqrt{c_T(i)} - \sqrt{c_P(i)}\big| > 0.04 \ \ \text{or}\ \ |t_T(i) - t_P(i)| > 0.08 \,\Big] \qquad \text{kept if } C > 100\ \text{km}^2$$

- *Tolerance 0.04 (`colourTolerance`)*: in the mid tones, that's about 10 of the 255 brightness
  levels on screen.
- *Limit 100 km² (`colourAreaKm2`)*: 0.15% of a level 6 tile, or 0.6% of a level 7 tile, about 380
  points at level 7. Level 6 is the finest colour level, except on open ground that isn't
  mountains (`openSquares`), where it goes to level 7 (a point every 610 m).
- *Why*: until 2026-11-18 it was 400 km², a value picked while building the colour pack, with no
  test behind it. It was lowered to 100 km² along with the deeper level on open ground, so the
  blended colour meets the land cover better as you zoom in (see "More distant colour and detail"
  below).

**Water (`water`): ground that ends up on the other side of the coast.** w is the share of water at
the point, and the coast is drawn where it crosses one half:

$$C = \sum_i A_i \,\big[\, (w_T(i) \ge 0.5) \neq (w_P(i) \ge 0.5) \,\big] \qquad \text{kept if } C > 1\ \text{km}^2$$

- *Limit 1 km² (`waterAreaKm2`)*: about 60 points at level 9. For example, a coast that shifts by
  150 m along 7 km of shore.
- *Why*: crisp coastlines were one of the very first goals for the ground, so almost any visible
  shift of the coast keeps the tile. That makes water the second biggest pack (331 MB). It was tested
  on 2026-11-18 (below), and four times the limit makes small rivers break up.

**Detail (`detail`): ground whose colour detail changes.** m is the detail multiplier for red, green
and blue, where 1 means no change to the colour:

$$C = \sum_i A_i \,\Big[\, \max_{c \in \{r,g,b\}} \big|m_{c,T}(i) - m_{c,P}(i)\big| > 0.05 \,\Big] \qquad \text{kept if } C > 100\ \text{km}^2$$

- *Tolerance 0.05 (`detailTolerance`)*: a 5% change in brightness or tint.
- *Limit 100 km² (`detailAreaKm2` in the surface recipe)*: 0.6% of a level 7 tile, or 2.3% of a
  level 8 tile. It's the same area as for distant colour, since you see both from about the same
  distances. Level 6 is the finest detail level, except in the bland squares, on open ground and in
  the filled-in forests (`detailFineSquares`, `openSquares`, `detailFillSquares`), where it goes
  to level 8 from the 500 m picture.
- *Why*: until 2026-11-18 it was 400 km² (the tool's default). It was lowered along with the
  colour limit (see "More distant colour and detail" below).

Only the height limits were chosen by comparing predicted sizes and screenshots. The other four
started out as judgement calls, and were tested on 2026-11-18 (below).

Every tile down to each pack's finest level gets measured, whether it's kept or not, so the
decisions files can tell you exactly what a different limit would keep, without baking anything.
`terrain decisions ../../data/base/water --what-if 0.25,0.5,1,2,4` prints the tiles and size for
each multiple of the limit. And `terrain decisions <a copy of a pack> --prune 4` turns a copy into
the pack that four times the limit would make. That only works for raising a limit; lowering one
needs a bake, for example `--update` on a copy, with the lower limit in a recipe.

### The limit test (2026-11-18)

Each pack was tried at a quarter, twice and four times its limit, at 2560 by 1440, in 15 views. The
views were picked where the decisions files showed the most tiles near the limit: rivers in Yakutia
and Russia, the Alaska coast, forest edges in Montana and Mongolia, the Kazakh steppe, deserts and
coasts at country zoom, and Europe. The higher limits were made by pruning copies of the packs, and
the quarter by baking those views again. Each picture was compared with the current one, pixel by
pixel and by eye at 2.5 to 3 times magnification (`docs/limit_test/limit_test.png`).

| Pack | ¼ of the limit | At the time | 2x | 4x | Largest change in a test view (2x / 4x) |
| --- | --- | --- | --- | --- | --- |
| Water | +54 MB | 332 MB | -9 MB | -28 MB | 1% / 7% of pixels; at 4x small rivers break up and vanish |
| Land cover | +34 MB | 415 MB | -12 MB | -51 MB | 1.5% / 6.5%; at 2x small forest clearings thin out, at 4x edges turn into steps |
| Distant colour | +12 MB | 67 MB | -8 MB | -22 MB | 0.14% / 0.7%, with almost none by more than 32 of 255 levels |
| Detail | +22 MB | 205 MB | -15 MB | -53 MB | 1.1% / 1.7%, and faint (the land cover changed in the same views too) |

A quarter of each limit changed at most 0.8% of the pixels in any view, so lower limits add size
without adding much you'd see. Water and land cover are right where their limits should be: higher
limits visibly lose rivers and small patches, and save very little. Distant colour and detail could
be raised (to about 1,600 km²) to save 20 to 50 MB each. The pixel differences were faint, but
they haven't yet been checked by eye on their own, separately from the other packs.

Both kinds of map are drawn by the terrain tool itself (`DetailPlan.cs` and `DecisionMap.cs`). It
colours one pixel at a time into an image in memory (`Canvas.cs`) and saves it as a PNG with its
own writer (`PngImage.cs`). The land outline comes from the height pack next to the one being drawn
(ground above sea level at level 5), and the text uses Windows' Segoe UI font.

### More distant colour and detail (test, 2026-11-18)

The other direction was tried too, so the blended colour would meet the sharp land cover better as
you zoom in: distant colour down to level 7 (a point every 610 m, instead of 1.2 km at level 6) and
detail down to level 8 (300 m, from the 500 m picture), both with a 100 km² limit instead of 400.
At the time, only the bland squares in `lists/detail_fine_squares.csv` had detail past level 6.
Each try was baked with `--update` into a copy of the packs, only inside ten test views (3 minutes
each), and compared with the current packs at 2560 by 1440.

**Everywhere** (`docs/limit_test/more_detail.png`):

- Flat open ground, seen from 300 to 500 km, gained the most. The soft blobs over the Sahara, the
  Po plain, the Montana plains and the Nile delta turned into fine mottling that matches the land
  cover patches next to them. Up to 2% of pixels changed in deserts and 5 to 7% on farmland, with
  almost none by more than 32 of 255 levels.
- Mountains hardly changed to the eye, even though they cost the most: 74 KB of new detail per 1°
  square in the test views, against 44 KB on flat ground and 22 KB in deserts.
- The Kazakh steppe didn't change, because its squares were already bland squares with the 500 m
  detail. Only the level 7 colour was new there.

Why does flat ground gain and mountains don't? In mountains, the slope shading (from heights down
to 150 m) already draws fine light and dark everywhere, and your eye reads that, not small changes
of colour underneath it. The detail also fades out on steep ground, so the picture's own shadows
don't clash with the game's, and mountain land cover changes kind every few hundred metres (forest,
meadow, rock, snow), which the land cover already draws sharply. On flat open ground there's no
shading to speak of, and one kind of ground (sand, fields, grass) covers whole regions, so all of
its variety has to come from the distant colour and the detail. When those are coarse, it looks
blurred. Mountains still store a lot because the finer slopes move where the detail fades out,
which changes the tiles without it showing.

**Open ground only** (`docs/limit_test/open_ground_rule.png`): the same change, but only in the
7,330 squares that were in `lists/open_squares.csv` at the time. That list is made by
`make_open_squares.ps1` from the bland survey: squares whose most common kind of ground is bare
ground, cropland, grassland, shrub, tundra, wetland or town, and whose shading varies by less than
0.06 (plains are below 0.02, the Alps about 0.15). Forest, ice and mountains are left out. In a
recipe it looks like this:

```
"openSquares": "../lists/open_squares.csv",   // detail to detailFineMaxLevel and
"colourOpenMaxLevel": 7,                      // colour to this level, in these squares
```

- The Sahara, Kazakh steppe and Nile delta views came out identical to "everywhere", and the Po and
  Montana plains nearly so. The Alps, the Rockies and the Amazon forest looked the same as before.
- What it misses: farmland mixed with forest, such as the Swiss plateau, southern Germany and the
  clearings in the Amazon, where forest is the most common kind in the survey patch. Those looked
  the same as before, not like "everywhere".

**Size, estimated for the whole world** (the new tiles per 1° square in the test views, by kind of
ground, times the world's squares of that kind; the views were picked for busy ground, so these
lean high):

| | Distant colour | Detail | Total |
| --- | --- | --- | --- |
| Before | 67 MB | 205 MB | 272 MB |
| Everywhere | +125 MB | +860 MB | about +1.0 GB |
| Open ground only | +50 MB | +295 MB | about +0.35 GB |

An earlier estimate of +0.4 to 0.6 GB for "everywhere" was scaled from tile counts and missed that
forest is both common and expensive (81 KB a square, across 2,946 flat forest squares).

**Adopted (2026-11-18).** `base_surface.json` now uses the open squares alongside the bland
squares. The whole-world bake took 26 minutes, and this is what came out:

| | Distant colour | Detail | Total |
| --- | --- | --- | --- |
| Before | 67 MB | 205 MB | 272 MB |
| After | 147 MB | 535 MB | 682 MB |
| Change | +80 MB | +330 MB | +410 MB |

So the estimate for open ground was actually a little low, not high. The graphics card holds the
same number of tiles as before (the screenshot test still passes with the same `ColourLayers` and
`DetailLayers`), so memory didn't change: 753 MB of graphics memory at 2560 by 1440 with either
bake. The packs from before are kept in `data/base` as `*-before-open`.

The first bake had a fault, fixed before this one. Wherever a tile reached into a listed square,
the baker went down to level 8 across the whole tile and stored the parts outside the squares too,
made from the coarse picture, and with the lower limit nearly all of them were kept. That put
level 8 detail over forests that weren't on either list and cost 48 MB. Those parts are now built
only so the tile above can be averaged, and never stored (`Built.Beyond` in `DetailBaker.cs`).

**Straight lines at the edges of the lists (fixed the same day).** In the Congo, the bland squares
were patches inside one big forest. A square only makes the list if the 20 km patch at its centre
passes the survey, so its neighbour, with a river or a clearing at its centre, might not. Where
they met, the detail switched from the 500 m picture to the 2 km one along the square's edge,
drawing a straight line through uniform forest. Half of the Congo's unlisted forest squares were
bland, but the 500 m picture didn't make their centre patch any less smooth; the other half didn't
score as bland, often because of a river or clearing in the patch. Neither is a good reason for
the forest to change.

The first fix tried, and dropped, faded the sharp detail out over the last 50 km inside the
lists. The line went away, but the forest near every edge got the blurry 2 km detail, which looked
worse.

The real fix is a third list, `lists/fill_squares.csv`, made by `make_fill_squares.ps1`
(`detailFillSquares` in `base_surface.json`; see `docs/limit_test/congo_fill.png`):

- Whole forest regions. A region is a patch of touching squares with the same most common kind of
  ground. Any forest region that's already at least 15% listed gets all its squares: the Amazon
  (513 more), the Congo (299), West Africa (50), Borneo (24), New Guinea (22), north Queensland
  (22) and two small patches.
- Gaps. Three times over, any square with at least 5 of its 8 neighbours listed joins in, which
  added 829 squares. A looser rule (4 of 8) kept on spreading and would have swallowed whole
  forests.

That came to 1,771 squares and 48 MB (detail 583 MB). The Siberian taiga and the forests of
Canada and the eastern US were left as they are, because they're only 3 to 4% listed (the bland survey's
patches in them still meet the rest along square edges), and listing them whole would add over
3,000 squares. The two packs together were then 730 MB, +458 MB on before.

**After the whole-square survey (2026-11-19).** The bland survey now scores 9 patches per square and
lists a square when 2 of them are bland and helped by the sharper picture (see "Finding bland
ground"). That gives 2,083 bland squares, the open list from both surveys (8,769), and the fill list
rebuilt from the whole-square kinds of ground (2,496; the rainforests come out as bigger regions,
and Indochina's forest qualifies too). The bake took 30 minutes: distant colour 153 MB, detail
655 MB, 808 MB for the two together, +536 MB on before the open-ground change.

## Which tiles are stored

The game draws mountains at their true height. At that scale, a finer tile hardly moves the
outline of the ground: even a 100 m height error is less than a pixel at the closest zoom. What a
finer tile does change is the slope shading. So the baker compares the slopes in each tile with the
slopes the game would show from the coarser tile above it, measured the same way the shader
measures them (`TerrainTool/DetailMeasure.cs`), and stores the tile when:

> the slope differs by more than `detailSlope` over more than `detailAreaKm2` of ground.

- `detailSlope` is rise over run: `0.06` means 6 m in 100 m, which changes the shading by up to a
  tenth of its brightness.
- `detailAreaKm2` is the same at every level. A level 9 tile covers about 1,500 sq km at the
  equator, so it's only stored when most of it is rugged. A level 7 tile covers 24,000 sq km, so a
  single range of hills is enough.

Raise either number for a smaller pack with softer mountains. To see what a change would do before
spending half an hour on a bake:

```
terrain plan ../../data/base/terrain recipes/base_earth.json --slope 0.08 --area 600 --map plan.png
```

`plan` measures every tile of an existing pack once, then predicts the tiles and megabytes per level
for the recipe (or for the `--slope` and `--area` you give it), and it can draw the map you'd get.
It only knows about the tiles the existing pack has, so it can predict settings that keep less, but
not more. To try settings that keep more, add `--stats` with the measurements saved from a fuller
pack: `terrain-bakes/detail_survey.csv` holds those of a 1.7 GB bake.

`detailAreas` in a recipe lets you set the detail by hand inside boxes, overriding the rule:

```json
"detailAreas": [
  { "name": "Alps", "bounds": [5, 44, 16, 48], "minLevel": 9 },
  { "name": "Antarctica", "bounds": [-180, -90, 180, -60], "maxLevel": 5 }
]
```

`minLevel` stores every tile down to that level inside the box, however flat it is (as long as the
sources go that far). `maxLevel` stores nothing deeper than that level inside the box.

To judge by eye what a level adds, the game can draw the same close-ups side by side with the
finest levels taken away:

```
godot --path . --resolution 1920x1080 -- --capture=<output folder> --detail-compare
```

## Recipes

A recipe (`recipes/*.json`) lists the elevation sources from bottom to top, and says where to
write the pack. Later sources cover earlier ones wherever they have data, so the coarse data for
the whole world goes first and the fine data for particular regions goes after it.

```json
{
  "name": "Base Earth",
  "output": "../../../data/base/terrain",
  "minElevationM": 0,
  "detailSlope": 0.06,
  "detailAreaKm2": 800,
  "sources": [
    { "path": "../../../../terrain-sources/etopo2022_15s", "maxLevel": 7 },
    { "path": "../../../../terrain-sources/copernicus_glo90", "maxLevel": 9 }
  ]
}
```

| Setting | What it means |
| --- | --- |
| `output` | The folder to write the tiles to, relative to the recipe |
| `sources` | From bottom to top. Each is either a `path` (a GeoTIFF or a folder of them) or a `pack` (an existing pack) |
| `minElevationM` | Anything lower is raised to this. `0` also lifts land below sea level. Use `null` to keep negative heights |
| `detailSlope`, `detailAreaKm2` | Which tiles get stored; see above. A `detailSlope` of 0 stores everything |
| `detailAreas` | Boxes where you set the detail by hand; see above |
| `maxLevel` | The deepest level to bake. Leave it out to use all the detail the sources have |
| `heightStepM` | Heights are rounded to this. `2` or `4` compresses better than `1` |
| `onlyBounds` | `[west, south, east, north]`: only rebuild the tiles touching this box (for mods) |

Each source can also have `bounds`, to give the extent of an image that has no location stored in
it; `valueScale` and `valueOffset`, to turn pixel values into metres (`metres = value x scale +
offset`); and `maxLevel`, to stop that source at a level even if its data is finer. `squares`
names a file of 1° squares (the `lat,lon` of the south-west corner, or `N24_00_W003_00`), and the
source is then used only inside those squares. The base recipe uses this to take ETOPO one level
finer only where the bland survey found relief that the coarser level hides.
`featherKm` (for a folder of 1° files) makes the source fade into the ones under it over that many
km inside the edge of the squares it covers, so its sharper detail doesn't stop along a straight
line. The base recipe gives Copernicus 10 km: where it stopped, the slope shading had changed in one
step from 90 m detail to 463 m, as a cross at 8° E and 46° N in the Alps.

Sources have to be GeoTIFFs in plain latitude and longitude. Uncompressed, LZW and Deflate files
are read directly; for anything else, convert them first with
`gdal_translate -co COMPRESS=DEFLATE in.tif out.tif`.

**Rebaking part of the heights.** After a source changes in one place (the 1946 valleys, say),
only that area needs baking again:

```
terrain bake recipes/base_earth.json --update 7,44,12,48
```

It works like the ground packs' update. The box is widened to whole level 6 tiles (2.8°), every
tile inside it is deleted and made again from the sources (and kept or dropped by the usual
rule), and tiles outside it are read from the pack as they are: the tile itself, or where it
wasn't stored, the part of its nearest stored ancestor that covers it. The coarser tiles that
reach outside the box are rebuilt too, but keep their stored heights outside it, so nothing else
on the map changes. Several boxes can go in at once, separated by semicolons.

On 2026-12-01 it was tested by rebaking the Alps (7–12° E, 44–48° N) into a copy of the pack with
nothing changed. It took 22 seconds, against a full bake. All 30,145 tiles were still there, every
tile inside the box came out byte for byte the same, and only 12 coarse tiles along the edge of
the box changed, by at most 4 m (two of the 2 m steps the heights are stored in) in a few samples.

The land cover goes one level finer than the heights in hills and mountains (`coverMatchHeights`),
so after an update that changes which height tiles are stored, update the ground packs over the
same box too.

## Sharing the baked packs

The base terrain packs and ground textures are shared as GitHub release assets. The tile packs
contain over 250,000 files and take roughly 2.7 GB. Each ZIP can be up to 2 GB.
- To install them, open the newest `terrain-<date>` release and extract the six pack ZIPs into
  `data/base`. The release's `packs.txt` lists file counts and sizes for the packs it covers.
- **Publishing them after a rebake:** `make_pack_release.ps1` zips each pack on its own into
  `terrain-bakes/pack_release` (stored without compressing again, since the tiles already are;
  that's much quicker and only about 1% bigger), writes `packs.txt` listing each pack's file count
  and size, and creates a release tagged `terrain-<date>` with all of them attached. It needs the
  GitHub command-line tool (`winget install GitHub.cli`), signed in once with `gh auth login`.
  `-ZipOnly` makes the zips without uploading them, and `-ReuseZips` uploads zips made earlier.

Each zip has to stay under 2 GB; the biggest, `terrain`, is about 1.2 GB.

## Getting the data

- **The whole world, coarse:** `download_etopo2022.ps1` fetches ETOPO 2022 (15″, ice surface) into
  `terrain-sources/etopo2022_15s`, about 5 GB. The base recipe stops it at level 7, about 610 m
  between points north to south, and at level 8 in the relief squares.
- **Mountains, sharp:** [Copernicus GLO-90](https://registry.opendata.aws/copernicus-dem/) comes as
  1° by 1° GeoTIFFs. The recipe stops it at level 9, about 153 m north to south.
- **Land cover in the far north:** WorldCover has no data north of about 82.8° N.
  `make_arctic_cover.ps1` fills that gap from the Natural Earth glacier outlines (1.6 MB; see the
  top of the script): ice inside them, bare ground outside. The recipe reads it as `landCoverFill`.
- **Land cover:** `download_worldcover.ps1` fetches ESA WorldCover 2021 at 160 m, about 1 GB in
  2,651 files, in 10 to 20 minutes. It needs GDAL. You only need it for baking the surface, and you
  can delete it afterwards.
- **The colour picture:** NASA Blue Marble, July 2004, 21,600 by 10,800, in
  `terrain-sources/bluemarble_2km` (copied from the Unity project).
- **The sharper colour picture:** `download_bluemarble500.ps1` fetches the 500 m Blue Marble
  (351 MB) and splits it into GeoTIFFs for `detailImages`. Again, you only need it for baking.
- **The timeless colour:** `download_brdf_climatology.ps1` fetches ECMWF's albedo climatology,
  1.2 GB; see "The timeless colour picture and the measured-colour map" below.
- **Ground texture samples:** see "Close-up ground textures" below.

To reproduce the base pack, point the ETOPO source in `recipes/base_earth.json` at your files. If
you need a new list of mountain squares, first bake a copy of the recipe with only the ETOPO source
and run `terrain rugged` on that pack. Then run `download_copernicus90.ps1` with the list to fetch
those squares, and bake the full recipe. You can add particular mountain or coastal squares to the
list before downloading.

The raw downloads go in `terrain-sources/`, next to the game projects, and aren't committed. When
you're replacing an existing pack, bake with `--output` pointing at a new folder, so the current
pack keeps working while the baker runs. Then move the finished pack into `data/base/terrain` to
switch to it.

## The surface: land cover, colour and water

What the ground looks like comes from four more packs, all baked together from
`recipes/base_surface.json`:

```
terrain surface recipes/base_surface.json
terrain preview ../../data/base venice.png 11.6 44.8 13.6 45.9 --heights ../../data/base/terrain
```

| Pack | Files | What each point holds | Levels |
| --- | --- | --- | --- |
| `data/base/cover` | `.tnsk` | What kind of ground it is: forest, shrub, grass, crop, city, bare, snow, water, wetland, mangrove or moss | 7 and 8, plus 9 where the heights are at level 9 |
| `data/base/water` | `.tnsw` | How much of the ground around it is water | 0 to 9 |
| `data/base/surface` | `.tnsc` | The blended colour of the land, and a tone for the water (how deep the sea is, or "lake") | 0 to 6, plus 7 on open ground |
| `data/base/detail` | `.tnsr` | How much the real colour of the ground differs from its kinds, as a multiplier | 0 to 6, plus 7 and 8 in the listed squares |

**Up close,** the game draws the land cover kind by kind. Each of the 4 by 4 points around a spot
gives its kind a smooth share depending on how near it is, and each kind's colour counts by its
share raised to `cover_sharpness` (2, set on the map material). Where one kind dominates, it's
drawn pure with a clean, curving edge. Where kinds are mixed, like rock, meadow and snow on a
mountainside, they blend. And a single odd point fades in rather than showing up as a square
(`CoverDrawing.cs`, and `cover_land` in the shader; `terrain preview` draws the same way). Each
kind's colour comes from `data/base/cover/cover_colours.png`.

**Coasts, lakes and rivers** come from the water tiles, which store how much of each spot is
water. The coast is drawn where that crosses one half, which places it more precisely than a
single point could. **Far away,** where many points share one pixel, the game fades to the blended
colour tiles. Those are the average of the same kinds, so zooming only ever sharpens the picture
and never changes its colours.

All of them use the same tile grid as the heights and only store a finer tile where it changes the
picture. Land cover goes down to level 8 (305 m) over plains, and one level finer than the heights
wherever the heights are finer than plains (`coverMatchHeights`, `coverLevelsBeyondHeights`). That
means level 9 (153 m) in hill and mountain country, where the patches of forest, meadow, rock and
snow are small. The water goes down to level 9 everywhere, because a stepped coast is where it
would show most. Over Italy and the Alps, the cover, water and colour packs take up 6.3 MB.

**Where the colours come from.** Each kind's colour is measured from the colour picture of the world
(NASA Blue Marble): it's the average colour of the picture's pixels that are mostly that kind,
within about 30 km. That keeps the real world's variety (the Sahara is redder than Arabia, and
Siberian forest is darker than the Amazon), while the picture's own shadows average away, so the
game's slope shading is the only light. The measured colours are kept next to the downloads, in
`surface_colours.bin` with a picture of them in `surface_colours.png`, and `--recolour` measures
them again. For the game they're saved as `cover_colours.png`: eleven world maps, one per kind, in
the same order as the table above. Repaint it in any image editor (or ship a repainted copy in a
mod's `cover` folder) to change what a kind of ground looks like, everywhere or just in one region.

**Detail.** Each kind's colour is an average over about 30 km, so wide areas of one kind, deserts
most of all, would come out as smooth blobs: the Sahara's dark plateaus, red sand seas and wind
streaks are all just "bare". `data/base/detail` (`.tnsr`, `DetailBaker.cs`) holds how much the
colour picture differs from what the kinds of ground predict, at least every 1.2 km and down to
305 m in the listed squares. It's a multiplier the game applies to the land both near and far, so
zooming never shifts the colours. It fades out on steep ground, where the picture shows its own
shadows. `terrain surface ... --detail-only` bakes just this pack, in a few minutes.

**The sea** is coloured by its depth (from ETOPO): light over shallows and shelves, dark over the
deep ocean. Water higher than `lakeAboveM` above the sea is a lake or river and gets the lake
colour. The colours themselves are set on the map material (`sea_shallow`, `sea_shelf`, `sea_deep`,
`lake_colour`), so you can change them without a bake.

| Setting | What it means |
| --- | --- |
| `coverOutput`, `colourOutput`, `waterOutput`, `detailOutput` | The folders for the four packs |
| `detailMaxLevel`, `detailTolerance`, `detailAreaKm2` | The deepest detail tiles (6), and when a finer one is stored |
| `detailImages`, `detailFineSquares`, `detailFineMaxLevel` | Sharper pictures for the detail, and the squares where they're used, down to `detailFineMaxLevel` (8) |
| `detailFineImages`, `detailFineSlopeStart`, `detailFineSlopeEnd` | Finer light and dark within each kind of ground (Sentinel-2, as ratio bytes: 128 + 64 × log2 of the ratio), made by `terrain s2detail`. Below `detailMaxLevel`, in the `detailFineSquares`, each tile is the `detailMaxLevel` tile as stored, spread over it, times this ratio, fading out on slopes between the two values. Where the ratio adds nothing the tile matches the one above and is left out |
| `detailFineUntexturedOnly`, `detailGroundTextures` | Optional. At `detailFineMaxLevel`, land with a standard `<kind>.png` in the ground texture folder takes its detail from the stored parent. Samples spanning several kinds keep fine detail in proportion to the area of untextured land. The usual `detailTolerance` and `detailAreaKm2` decide whether the tile is stored. Coarser detail is kept as before. The folder path is relative to the recipe |
| `detailMidImages`, `detailMidSlopeStart`, `detailMidSlopeEnd` | Mid-range light and dark from Sentinel-2 (`terrain s2mid`), in place of the detail picture's, multiplied into the `detailMaxLevel` tiles and fading out on slopes between the two values (0.06 and 0.15), over each sample and its neighbours. Where it is used, the `detailFineImages` below leave out the part level 6 already shows, so the light and dark between about 1 and 2 km is not counted twice |
| `detailImagesEverywhere` | Use the sharper pictures for every detail tile, to `detailMaxLevel`, whatever `openSquares` or `detailFineSquares` say (the timeless map needs it) |
| `openSquares`, `colourOpenMaxLevel` | Squares of open ground (from `make_open_squares.ps1`) where the detail goes to `detailFineMaxLevel` and the blended colour to `colourOpenMaxLevel` (7) |
| `detailFillSquares` | More squares for the sharper detail: whole forest regions and gaps (from `make_fill_squares.ps1`) |
| `detailSlopeStart`, `detailSlopeEnd` | The range of slopes over which the detail fades out, where the picture shows its own shadows |
| `landCover` | The folder of WorldCover GeoTIFFs (`download_worldcover.ps1`, 160 m) |
| `landCoverFill` | A folder of land cover in the same form, used only where WorldCover has no data (`make_arctic_cover.ps1`: north of 82.8° N) |
| `pictureNorthLimit` | The latitude where Blue Marble stops having real pictures (80); the detail fades out half a degree before it |
| `colourImage` | The colour picture of the whole world, as a plain latitude and longitude PNG |
| `pictureEdits` | A folder of hand-made fixes laid over the colour pictures (`../picture_patches`, see "Fixing the colour picture by hand") |
| `elevation` | Whole-world elevation including the sea floor, for the sea colour and for Antarctica |
| `maxLevel` | The deepest water and land cover tiles |
| `coverMinLevel`, `coverMaxLevel` | The land cover levels; it's drawn sharp from `coverMinLevel` down |
| `coverMatchHeights` | A height pack: the land cover goes as deep as its heights wherever they're finer than `coverMaxLevel` |
| `coverAreaKm2` | A finer land cover tile is stored where it changes the kind of land over more than this |
| `colourMaxLevel`, `waterMaxLevel` | The deepest blended colour and water tiles |
| `colourTolerance`, `colourAreaKm2` | A colour tile is stored where it changes colours by more than the tolerance over more than the area |
| `waterAreaKm2`, `waterSteps` | A water tile is stored where it moves the coast across more than this; the water share is rounded to this many steps |
| `colourQuality` | The JPEG quality of colour tiles (85) |
| `colourRadiusKm` | How far around each kind's colour is averaged |
| `colourForestCap` | How much brighter than the forest over about 180 km a measured forest colour may be (1.15); 0 turns the limit off |
| `classColours` | Fixed colours for kinds of ground, replacing the measured ones, for example `"built": [0.45, 0.43, 0.41]` |
| `landCoverEdits` | A folder of repainted land cover files used in place of the originals (`terrain era`, or `terrain coveredit` for a modder's own area); the bake compares the two and remakes the pattern where the ground changed |
| `coverColourEdits` | A repainted `cover_colours.png`: the distant colour and the close view follow it, the pattern stays measured against the colours as they were |

`--region west,south,east,north` paints just one box into empty folders, so you can try out
settings in a minute instead of waiting for a full bake. Its coarse tiles are only right inside the
box, so it's for experiments only, never for the packs the game uses.

`--update west,south,east,north` rebakes one area of the existing packs after its data or settings
have changed (a land cover fix, a repainted region), in a minute or two instead of half an hour:

```
terrain surface recipes/base_surface.json --update -60,80,-10,84
```

The box is widened to whole level 6 tiles (2.8 degrees). Everything inside it is rebuilt and
written again, and any old tiles there that are no longer worth keeping are removed. The coarser
tiles that reach outside the box are rebuilt too, but keep their stored values outside it, so
nothing else on the map changes. You can do several boxes at once by separating them with
semicolons. Only a change that affects the whole world (a new colour table, or a new detail or
water setting) needs a full bake. It was tested against a full bake over the Alps: the same tiles,
identical inside the box, and the coarse tiles above it within a few levels (from JPEG rounding at
the edge of the box). `terrain compare` on two cover, colour, water or detail packs shows
differences like these level by level.

WorldCover leaves out Antarctica, so there the land and coast come from the elevation instead, and
the coastline is softer.

## The timeless colour picture and the measured-colour map

The game starts in January 1946 and runs for decades, so the map shouldn't be stuck in Blue
Marble's July. The plan is a timeless base first, a typical year without snow, with the seasons
laid over it later. `terrain timeless` makes that base picture from ECMWF's land albedo
climatology (version 2.0): NASA MODIS measurements of every month of 2017 to 2021, averaged, with
snow taken out and gaps filled. It's 5.6 km a pixel, measured in the same years as WorldCover, has
real values all the way to the poles, and has no clouds or satellite seams.

The map it feeds has five packs, like the satellite map: heights, land cover, water, the distant
colour (`colour`, `.tnsc`) and the light and dark detail (`detail`, `.tnsr`). The colour pack also
holds the measured colour of each kind of ground (`cover_colours.png`) and the seasons and snow.
No colours are picked by hand: every colour is measured from the picture.

```
powershell -File download_brdf_climatology.ps1
powershell -File download_brdf_climatology.ps1 -Pattern -Months 1,4,7,10
powershell -File prepare_brdf_climatology.ps1 -Pattern
terrain timeless recipes/timeless.json --months
terrain timeless recipes/timeless.json --pattern
terrain surface recipes/modern_timeless.json --recolour
terrain colourpack ../../../terrain-bakes/modern_timeless/surface ../../../terrain-bakes/modern_timeless/detail ../../../terrain-bakes/modern_timeless ../../../terrain-bakes/modern_timeless/cover
```

To assemble a second map with picked level 8 detail, give `terrain colourpack` a separate map folder and add `--level8-tiles <selected.csv>` from `terrain detailselect`. The list starts with `level,x,y` and may include the detector's scoring columns. The map's detail pack keeps every detail tile through level 7 and the listed level 8 tiles; its colour pack keeps every colour tile. A listed tile must exist in the input detail pack.

1. **`download_brdf_climatology.ps1`** fetches the red, green and blue bands (MODIS bands 1, 4
   and 3) of every month, with a quality file for each, into `terrain-sources/brdf_climatology`:
   72 files, 1.2 GB, public and with no login. The list of files is `brdf_climatology_files.csv`.
   `-Pattern` adds the 1 km white-sky albedo and its quality files, about 0.9 GB a month;
   `-Months 1,4,7,10` limits those to four months (3.7 GB), enough for a pattern that is there
   all year. A finished file gets a `.ok` file next to it, so running it again carries on where
   it stopped.
2. **`prepare_brdf_climatology.ps1`** turns each HDF5 file into tiled GeoTIFFs. It writes the 5.6 km files
   to `terrain-derived/brdf_climatology/tif` and, with `-Pattern`, the 1 km files to `tif_1km` beside it, with the grid's
   position set. It needs GDAL and its HDF5 plugin.
3. **`terrain timeless`** works out the colour of each pixel looking straight down with the sun
   45° from straight up, the same for every place and month, so the sun of no season shows in the
   ground's colour. A month counts more when ECMWF marks its value as seen that month, and less
   when it was borrowed from nearby months (`qualityWeights`). The months are averaged as a
   geometric mean, so a bright month doesn't outweigh a dark one. It takes 1.5 minutes and writes:
   - `timeless.png`, the picture for the surface bake, with the sea filled from the nearby land
     so coasts don't bleed blue (the bake never uses the picture's sea);
   - `timeless_r.tif`, `timeless_g.tif` and `timeless_b.tif`, the reflectance itself;
   - `support.png`, how many good months each pixel had: black is few, white is twelve, and red
     is none (43 pixels in the world);
   - `month_01.png` to `month_12.png` with `--months`, for checking the seasons.
4. **`terrain timeless ... --pattern`** makes the sharper picture: `timeless.png` times the light
   and dark of the 1 km albedo, each pixel over the average round it within about 3 km (a pixel of
   the 5.6 km picture), as a geometric mean over the months. The 1 km albedo measures light from
   every direction rather than looking straight down, so only its pattern is used, and the sharper
   picture averages to the 5.6 km colour. It writes GeoTIFF parts, one per 10° block, into
   `pattern_1km` (emptied first; the 1 km quality files in the same folder are skipped), which
   `modern_timeless.json` reads as its `detailImages`. The 1 km albedo is
   about as sharp as Blue Marble's 2 km picture, not truly 1 km: five years of monthly fits
   soften it.
5. **`terrain surface recipes/modern_timeless.json`** bakes the modern ground (WorldCover 2021,
   without the 1946 changes) in the new colours, into `terrain-bakes/modern_timeless`. Each kind's colour
   is measured from `timeless.png`, and the detail from the sharper picture, to level 6 (1.2 km)
   everywhere, steep ground included: the fading on slopes that hid Blue Marble's shadows
   (`detailSlopeStart`) is off, since the albedo has none and fading would only remove the
   mountains' own light and dark.
6. **`terrain colourpack`** puts the bake's distant colour into the map folder as its `colour`
   pack and copies `cover_colours.png` in beside it. The map's `detail` pack is the bake's own
   detail folder, left where it is, or a copy of it when the map folder is elsewhere (as with
   `--level8-tiles`). Each pack keeps its own tile tree and the game fills a missing tile from that
   pack's coarser tiles, so a rebake, a fix or a mod touches only the pack that changed. A new pack
   is built in a folder beside its place and only then swapped in, so a run that stops halfway
   leaves the old pack alone.

Until December 2026 the two were joined into one colour pack of `.tnsg` files, each holding both
halves. The game no longer reads those. `terrain splitcolour <map folder>` splits one from an
older release into `colour` and `detail`, byte for byte, and keeps the joined pack as
`colour.joined` until you delete it.

**In the game,** a data folder whose `colour` pack holds `.tnsc` tiles is drawn as the
measured-colour map ("Measured colour (five packs)"); the satellite map's `surface` pack is not
needed with it. The base map alone decides this: a mod's colour tiles never switch a satellite base
over. Far away the game shows the distant colour times the detail; up close it draws the land cover
kind by kind, each kind in its measured colour, times the same detail, so zooming sharpens the map
without changing its colours. Run it with `-- --data-base=../terrain-bakes/modern_timeless`;
`--authored-surface` still picks the hand-painted 1946 pack instead.

**The tone curve** turns reflectance into the picture's colours. It's kept in
`tools/terrain/timeless_tone.csv`, a small table of reflectance and red, green and blue that can be
edited by hand. The first run fits it to Blue Marble's July, so the map keeps its familiar look:
for each level of reflectance, the middle of the Blue Marble colours of the pixels at that level,
leaving out coasts, the far north and south, and white (cloud and snow). Only the reflectances
that hold all but the darkest 0.1% and the brightest 0.5% of the samples are kept, and past the
last row the curve runs straight up to white: holding the brightest sand's colour made Greenland
and Antarctica tan. `--retone` fits it again.

| Setting in `timeless.json` | What it means |
| --- | --- |
| `climatology` | The folder of GeoTIFFs from `prepare_brdf_climatology.ps1` |
| `output` | Where the pictures go |
| `solarZenithDeg` | How far from straight up the sun is (45) |
| `qualityWeights` | How much a month counts, by ECMWF's quality status (listed in the quality files): `[first, last, weight]` |
| `qualityLayer` | For quality files with several layers, the one to read; ECMWF's have one |
| `tone` | The tone curve file |
| `toneReference`, `toneMonth` | The picture and month the tone curve is fitted to (Blue Marble, July) |
| `pattern`, `patternOutput` | The 1 km albedo GeoTIFFs (`NAME_B1_m07.tif`) and where `--pattern` writes the sharper picture |

Two surface settings changed for this picture. The colour of each kind of ground used to need 15
pixels of it nearby to be trusted; that's now counted in Blue Marble's pixels (60 a degree), so a
coarser picture is trusted on the same amount of ground. And `colourForestCap` (1.15) keeps
Blue Marble's forest in cleared country from coming out pale; `modern_timeless.json` sets it to 0,
which turns it off, as the climatology and WorldCover see the same years.

**First test (2026-12-04),** with the 5.6 km picture for the whole world and the 1 km pattern only
in five sample windows read from ECMWF's server (pictures in `docs/timeless_test`):
- The picture has no clouds, no seasonal snow and no seams, and its colours are close to Blue
  Marble's (`timeless_world.jpg` beside `bluemarble_world.jpg`).
- In Libya the colours match today's map, but up close it is softer: the detail stops at 1.2 km,
  where today's goes to 305 m in the open-ground squares from Blue Marble's 500 m picture, and
  dark rock is a little muted (`libya_close.jpg`, today's map on the left).
- In Rondônia, cleared land is an even olive green instead of Blue Marble's dry-season tan: the
  colour of a typical year, when pasture is green for most of it. The fishbone of clearings comes
  from the land cover; the 1 km pattern adds little at that size (`rondonia.jpg`).
- Blue Marble's 500 m picture isn't used for finer detail, as it would bring its seams and clouds
  along. Below 1.2 km the map's variation comes from the land cover's edges and the close-up
  ground textures.

### Months and snow

The timeless map can show each month (the [ and ] keys in the game, for now). Two bakes make the
files, both for the whole world and all twelve months unless `--region` or `--months` says less:

```powershell
terrain seasons recipes/modern_timeless.json ../../../terrain-bakes/sentinel2_shared/seasons
terrain snow ../../../terrain-derived/snow_cover_mod10cm/tif recipes/modern_timeless.json ../../../terrain-bakes/sentinel2_shared/snow --forest ../../../terrain-derived/snow_cover_mod10cm/forest/forest_visibility.png
```

`colour/seasons` (7 MB) holds three files a month:
- `kind_MM.png`: how much each kind of ground's colour changes that month, one 720 x 360 map per
  kind, stacked. Crops brown after harvest everywhere they grow, for example.
- `far_MM.png`: how much the colour of each half-degree cell changes, for the distant view. It is
  worked out from the final land cover and the repainted kind colours, so a modder's repaint of
  the cover or of `cover_colours.png` carries into every month.
- `adjust_MM.png`: how far a cell's own change in the monthly pictures differs from what its kinds
  predict, between a half and twice. The Sahel greening in October is stronger than its grass and
  shrub on average, for example. Both the far colour and the kinds up close take it, so the two
  agree.

All three store a change as 128 + log2(change) / 3 x 127, so 128 is no change. `--place` also
writes `place_MM.png`, each cell's change straight from the pictures, for comparison only.

`colour/snow` (39 MB) holds `snow_MM.png`, the share of the ground under snow each month
(grey, 7200 x 3600, NASA's MOD10CM averaged over 2017-2021), and two files for all months:
- `snow_visibility.png`: how much of the snow on the ground shows from above. Red is the cell's
  average over its kinds of ground; green is the trees' own, measured from Blue Marble's winter
  pictures (`terrain forestsnow`, then `terrain forestmap`). Dense spruce shows about a third of
  the snow under it, Siberia's leafless larch two thirds or more.
- `visibility.txt`: the other kinds' visibility, which the game reads: grass, crops and bare ground
  show all of it, built-up land 0.7, mangrove 0.3.

The game draws snow on little of the ground faded out (none below 10%, all of it from 60%), so a
place snowy only some years does not get a thin white wash. Among trees, the snow keeps the
canopy's close-up pattern.

## Fixing the colour picture by hand

Blue Marble has faults that no setting fixes, such as the seams between its satellite passes (see
"The colours" in `docs/terrain.md`), a leftover cloud or a smear. Fixes for them are kept in
`tools/terrain/picture_patches` (the surface recipe's `pictureEdits`) and laid over the picture
during a bake. The Blue Marble files themselves are never changed, so deleting a patch undoes it,
and a fresh download of the pictures keeps every fix.

A patch is two files with the same name:
- a PNG cut from one of the two pictures, at that picture's own pixel size;
- a JSON file saying which picture it belongs to and where its top-left pixel sits, for example
  `{ "picture": "500m", "x": 30480, "y": 22992 }`. x and y count pixels from 180° W and 90° N: 240
  a degree in the 500 m picture, 60 a degree in the 2 km one.

Transparent pixels are left as they were, so a patch can be any shape, and half-transparent ones
blend. Where patches overlap, the one whose name sorts later wins, except that the `deblock_` patches
lie over all the others, as they're made from the picture with the others already laid over it. A 500 m patch also changes the
2 km picture under it: each 2 km pixel is scaled by how much the patch lightened or darkened the 4
by 4 pixels of the 500 m picture under it, so the map looks the same zoomed out as zoomed in.

### Painting a patch

GIMP, or any editor that keeps transparency, works:

1. Cut the area out. This writes the 500 m pixels of a box to `my_fix.png` and its position to
   `my_fix.json`:
   ```
   terrain picture recipes/base_surface.json -53,-8,-52,-7 picture_patches/my_fix.png --sharp --export
   ```
   Without `--sharp` it cuts from the 2 km picture.
2. Edit `my_fix.png` without changing its size. Erase everything that isn't being fixed to
   transparent, and export it as a PNG with an alpha channel.
3. Look at the result with `terrain picture recipes/base_surface.json -53,-8,-52,-7 check.png --sharp --patched`.
4. Bake it (see below).

### Evening out a satellite strip

A strip taken through a different haze is lighter or darker all along, with straight edges. Three
commands find it and fix it:

1. **`terrain seam recipes/base_surface.json --scan -57,-10,-47,-2`** looks for seams in a box. In
   each band of 1° of latitude, it tries every straight line at a range of tilts and prints the
   ones that forest is steadily lighter on one side of. A real seam shows up as hits that join from
   one band to the next for hundreds of km, all tilted the way the satellite's track runs (in
   Pará, about a fifth of a degree west for every degree south). Rivers, clearings and the edges
   of reserves give short or wandering hits. The scan joins hits that line up from band to band
   into seams, and lists those 3 or more bands long, strongest first, each with its length, its
   step in every band and its polyline. Most of what it lists is still real ground: a river
   valley, the edge of a rock plateau. A swath edge keeps the track's tilt (about 0.2° of
   longitude per degree of latitude, divided by the cosine of the latitude) and the same sign of
   step all along, so anything tilted otherwise, or whose step changes sign, can be dropped. Look
   at what's left with `terrain picture ... --sharp --contrast 2.5` before patching it: only some
   seams show. `--kind bare` scans desert instead of forest.
2. **`terrain seam recipes/base_surface.json "<lon,lat;lon,lat>" --trace`** starts from a rough
   line along a seam, snaps it to the seam nearby, and follows the seam in pieces of about 55 km,
   never more than about 8 km off the whole line. It prints each piece's step ("the west side is
   12% darker") and how many short stretches of it agree, then the polyline. On ordinary forest
   with no seam, a line measures up to about 4%, with 60% to 77% of its stretches agreeing. A
   seam measured 6% to 24%, with nearly all of them agreeing. Without `--trace` it prints only the
   snapped line. `--profile` prints the forest's light at each distance across the line as given,
   and `--patched` measures the picture with the patches laid over it, to check a fix.
3. **`terrain band recipes/base_surface.json <name> "<outline>"`** makes the patch. The outline
   runs down one seam's polyline and back up the other's. All round it, on cells about 3 km
   across, the tool compares the forest just inside with the forest just outside, per colour.
   Each cell takes the median of those along about 12 km of the edge, as a single cell can fall
   on a clearing. Inside, the correction is the smoothest one that meets those values at the edge,
   so the strip fades from matching one side to matching the other, while the rivers, clearings
   and hills in it stay as they are. Where a side of the outline crosses no seam, the correction
   fades to nothing there. The band measures against the patches already made, so strips next to
   each other can be done one after another.

The sides of the outline have to follow the seams to within about a km. A side 4 km off took in
forest from the far side of the seam, which measured only half of the step. Copy the traced
polylines in rather than drawing them by hand, and keep the outline in a `<name>.outline.txt`
beside the patch so it can be made again.

For example, Pará's first patch (`para_strip_1`) evens out the strip between 51.6° W and 54.5°
W, from 4.3° S to 10.9° S. The traced sides bent up to 9 km off the seams in places, and the
step stayed there. Checked piece by piece with `--profile`, straight lines sat within about 2 km
of both seams all along, so the outline uses those. Passing the outline itself as `--seam` (with
its first point again at the end, to close it) measures every side right beside the line:

```
terrain band recipes/base_surface.json para_strip_1 "<para_strip_1.outline.txt>" --seam "<the same, closed>" --line-width 2
```

To check a patch, measure the step 2 to 3 km either side of the seam, not right at it: the pixels
on the line itself are a blend of the two passes, and outside a strip the patch doesn't reach
them, so right at the line a well-made patch still looks overdone by half the old step.

### Evening out a single seam

Where only one edge of a strip shows, as in Gabon and the Sahara, there's no strip to outline.
Two patches meet halfway at the seam instead, one on each side:

1. **The east side first, with `--share 0.5`**, which takes away half the step: the land east of
   the seam is brought halfway to the land west of it.
2. **Then the west side**, with the default share of 1, which matches the land east of it, as
   already patched.

Each outline is the seam's polyline and the same line moved about a degree off (the patch fades to
nothing across it). Three more options keep the patches from leaving lines of their own:

- **`--seam <polyline>`** names the seam. Only the side of the outline along it is measured, and
  the other sides are held at no change. The measure along the seam takes only the pixels just
  beyond the blended line on each side (4 pixels, about 2 km), with a median along 6 km of it.
  Whole cells up to 6 km off took in real ground: in the Sahara, a dark ridge beside a pale plain
  measured as a step of 30%, and the patch made a seam where there had been none. A measured
  pixel also has only the chosen kind of ground within 3 pixels of it, as forest beside a river or
  a clearing is darker or paler than the forest further in: where the Xingu ran along one side of
  Pará's strip, it doubled the step measured, and the patch drew a pale band down the river. Where
  fewer than 20 such pixels are left on either side, as among the clearings along BR-163, every
  pixel of the kind counts instead, or that stretch would get no correction at all.
- **`--line-width 2`** gives the pixels within 2 of the seam (about 1 km) the colour of the
  corrected land just beyond them. Those pixels are often a blend of the two passes, a thin pale
  line that shows once the step either side is gone.
- **The polyline has to sit on the seam to within about a km.** Snapped in 55 km pieces, Gabon's
  bent up to 5 km off near 3° N, and the patch left a bright streak there. A straight line through
  both ends, checked piece by piece with `--profile`, sat within a km all along. Pieces snapped
  shorter than about 30 km follow the ground, not the seam.

Where the seam fades out, the patch should stop. In the Sahara, south of 24.5° N the line ran
along a real fault at the edge of a dark ridge, with no step at the line itself, and patching it
there lightened the ridge and drew a bright line down it.

`gabon_seam_east`/`gabon_seam_west`, `sahara_seam_east`/`sahara_seam_west`, `para_seam_2_east`/`para_seam_2_west` (along BR-163, west of Pará's strip), and three pairs in Colombia (`guainia_seam_*`, `putumayo_seam_*` and `leticia_seam_*`) were made this way
(the Sahara's with `--kind bare`), for example:

```
terrain band recipes/base_surface.json gabon_seam_east "<gabon_seam_east.outline.txt>" --share 0.5 --seam "13.1735,4.0035;12.5204,1.0146" --line-width 2
terrain band recipes/base_surface.json gabon_seam_west "<gabon_seam_west.outline.txt>" --seam "13.1735,4.0035;12.5204,1.0146" --line-width 2
```

To make them again, delete both patches first: the east one is measured against everything
already patched, so an old west patch would throw it off.

### Smoothing out compression squares

The 500 m picture is stored as JPEGs, one for each 90° square of the world, so it comes in blocks
of 8 by 8 pixels (2 km) that line up with every 8th pixel counted from 180° W and 90° N. Each block
is close to one flat colour. On most ground that doesn't show, but in smooth, dark forest a block
of a slightly different colour stands out as a square. Most of Gabon was a patchwork of bluish and
yellow ones, probably from one hazy satellite pass.

`terrain deblock recipes/base_surface.json --scan <box> --csv out.csv` measures each half-degree
cell of land two ways:
- **How blocky it is:** how much more the colour (blue against green and red against green) steps
  across the lines of the 8-pixel grid than between pixels inside a block. Brightness alone didn't
  work, because smooth forest in Pará scored as high as the squares. By colour, Pará scored 1.0 to
  1.6, Gabon 2.6 and the worst of the Congo 3.8 to 4.6. 87% of the world's land scored 2 or more:
  the blocks are everywhere, and this score doesn't say where they show.
- **How many blocks are odd:** the share of blocks whose colour is more than 6 levels off the
  median of their own and their 8 neighbours'. That's what shows. Gabon's worst cell had 15% odd
  blocks, against 1% to 5% in the forest round it.

The CSV also gives each cell's share of land and of forest. Looking for squares worldwide meant
keeping cells nearly all forest (95%) and smooth inside the blocks. Mountains, fields and
clearings have odd blocks that are real. Of those cells, only Gabon's showed squares. The others,
in the hills of Myanmar and north-east India, New Guinea, Borneo, Siberia and Maine, were real
hills, rivers and logging. `--except deblock_gabon` measures the picture without that patch.
`--phases <box>` prints the step at each of the 16 places in a 16-pixel stretch, which is how the
8-pixel grid was found.

`terrain deblock recipes/base_surface.json <name> <w,s,e,n>` makes a patch `deblock_<name>` over a
box:
- Each block's colour becomes the median of its own and its 8 neighbours' colours. An odd block
  takes its neighbours' colour, and a real feature bigger than a block stays.
- Each pixel gets a smooth blend of those colours between the blocks' middles. That removes the
  squares' edges, but also the forest's grain, and a first try that kept a quarter of each pixel's
  own detail showed in the game as a smooth, foggy rectangle.
- So the grain is borrowed from the nearest square degree outside the box that is at least 90%
  forest and has under 0.5% odd blocks. It is laid over the box again and again, mirrored each
  time so no seam shows. Each borrowed pixel's difference from the same smooth blend of its own
  square's blocks is added on, kept to twice its usual size. That brings the mottling from block to
  block as well as the grain inside each block, and a river or clearing in the borrowed square
  comes over as no more than a speckle.
- The nearest clean square was chosen, not the cleanest. The cleanest one, at 15° E, 2° N, had
  half the grain of the forest just east of Gabon, and the patch looked soft against it.
- The patch fades in over the box's outer 8 blocks (16 km). Blocks more than a quarter water, and
  those next to them, are left alone, so coasts and lakes keep their shape, and water pixels are
  never changed. Counting any water at all first left a row of squares along the Ntem river,
  which the map doesn't draw as water.

The `deblock_` patches lie over all the others, because they're made from the picture with the
others laid over it. `deblock_gabon` covers 8.5° to 13° E, 3.6° S to 3.4° N: 26,558 blocks of
land, 19,522 smoothed fully and 4,559 partly, with the grain of the forest at 13° to 14° E, 2° to
3° N. It stops short of the Niari valley in Congo, whose light rectangles are farmland 20 to 30
km across, not squares. The savanna of the Ngounié came out as soft tan bands instead of a
patchwork.

### Baking a patch

`terrain surface recipes/base_surface.json --changed` (or `bake_changed.ps1`) finds the patches
that were added, changed or deleted, since they're listed with their boxes in the cover pack's
`inputs.txt`, and rebakes the ground over them. `--update` over the patch's box does the same
without the check. Pará's patch took 29 seconds.

## The 1946 map: another year's ground

The game is set just after the Second World War, but WorldCover shows 2021. `terrain era` makes
edited copies of the WorldCover files that need to change, and the surface bake reads those in
place of the originals. The modern files are never touched.

```
terrain era recipes/era_1946.json
```

It writes the edited files to `terrain-derived/worldcover_1946` and the water level of each lake
to `terrain-derived/lake_levels_1946`. A surface recipe uses them through two lines:

```
"landCoverEdits": "../../../../terrain-derived/worldcover_1946",
"elevationEdits": "../../../../terrain-derived/lake_levels_1946",
```

It does two things: it refills lakes that have shrunk since then, and it drains reservoirs built
after 1946.

### Refilling lakes

Each lake is listed in `era_1946.json` with
its 1946 water level, a point in the lake and a box around it. Everything in the box that's no
higher than the water level in ETOPO, and joined to that point, becomes water. For example, the
Aral Sea at 53 m comes back over the dry sea bed, and its islands stay land because they stand
higher. A few things keep the result clean:
- Outside the box the water may still go on, but its level drops (1 m every km, or
  `taperMPerKm`), so where the box crosses flat ground the shore follows the lie of the land
  rather than a straight line. Past 30 km it stops.
- Water already there counts as part of the lake up to 10 m above its level. The salt pans in the
  Dead Sea's southern basin stand a few metres higher than the 1946 sea did, and without this
  their walls stayed as stripes of land.
- Gaps of land up to about 300 m wide, and specks under 1 km², are filled in.

The tool prints each lake's area next to its known area at the time, to check against.

On 2026-11-30 it refilled six lakes:

| Lake | 1946 level | Area made | Known area then |
| --- | --- | --- | --- |
| Aral Sea | 53 m | 63,290 km² | about 68,000 km² |
| Lake Chad | 282 m | 20,221 km² | about 22,000 km² |
| Lake Urmia | 1,276 m | 5,232 km² | about 5,200 km² |
| Great Salt Lake | 1,279 m | 4,093 km² | about 4,000 km² |
| Lake Sevan | 1,915.5 m | 1,358 km² | about 1,416 km² |
| Dead Sea | −393 m | 1,040 km² | about 1,000 km² |

`docs/era_1946` has the Aral Sea and Lake Chad before and after. Lake Chad even came back with the
islands of drowned dunes along its eastern side that old maps show.

The Caspian is left alone: its 1946 level was within about a metre of today's, which is finer
than ETOPO can tell apart.

**Lagoons drawn by hand (`waterAreas`).** Coastal lagoons at sea level can't be refilled by
level, as that floods the whole coast. Each is an outline, `maxHeightM` and the known area:

```
{ "name": "Lake Burullus", "maxHeightM": 2, "areaKm2": 550, "outline": [[30.55, 31.47], ...] }
```

Inside the outline (by more than a margin wandering up to 3 km, so the shore doesn't follow the
drawn line), land no higher than `maxHeightM` in ETOPO becomes water, except towns and bare sand,
which is what the bars between a lagoon and the sea are made of. The four in the recipe (Manzala,
Burullus, Idku and Maryut) came out at 1,165, 523, 81 and 134 km² on 2026-12-02, against about
1,300, 550, 130 and 200 in the 1940s.

### Draining reservoirs

The recipe lists 58 reservoirs and man-made lakes, each with the year it was finished. Those
finished after the recipe's `year` are drained; the rest stay, so the same list works for other
years. There was no dam list free to use in a game: GRanD is for non-commercial use only, and
Global Dam Watch needs a form filled in. So the list was written by hand, with each dam's place
looked up roughly, and checked by the area each one came out at and by pictures.

For each reservoir:
1. **Finding it.** The biggest body of water within 5 km of the dam's given place is the
   reservoir. The nearest water is often a pond or the river below the dam, and the dam's place
   is only roughly right. `bridgePixels` joins water across gaps narrower than that many pixels,
   for reservoirs in canyons narrower than WorldCover's 148 m, such as Lake Powell, which
   otherwise break into pieces.
2. **Growing the box.** Wherever the box cuts across more water than three times the river's
   width, it grows by 0.25° on that side, up to four times. The tool prints the box it ended up
   with, so it can be put into the recipe.
3. **The river.** Wherever water leaves the box (the river coming in, the river going out, a big
   side river), a river is drawn from there to the dam, along the middle of the old valley, as
   wide as the water where it leaves the box, but no wider than `riverWidthM`. The middle is
   found by a shortest path that costs more the nearer it gets to the shore, and more or less by
   smooth noise with bends about six river-widths across (5 to 10 km for the Volga), so the river
   winds as real ones do. The path is a chain of single pixel steps, which looked jagged as it
   was, so it's then smoothed: each point moves to a weighted average of the points round it along
   the path (about 2.5 river-widths across), which takes out the stair steps but keeps the bends.
   The longest river is drawn first, and the others join it where they meet it, so two rivers
   sharing a stretch don't come out as two lines side by side.

   Rivers that meet the reservoir across a dam rather than the edge of the box are joined too:
   any water within `linkKm` (2 km) of the old shore that runs on at least 12 km past the box (the
   river below the dam), or covers over 20 km² (another reservoir upstream), gets a river to the
   dam and a short link across the dam. Lake Assad needed this: the Euphrates comes into it from
   the Tishrin reservoir, across a dam, and without it the river vanished between the two dams.
   Ponds near the shore are left out, so no rivers get dug to them. Where the land cover breaks a
   river into pieces, so it isn't found by itself, `inflows` names where it comes in: the Ili
   above Kapchagay is braided, and stops 6 km short of the reservoir in WorldCover.

   Many rivers are too narrow for WorldCover to show where they come in (the Volta, the
   Missouri above Lake Sakakawea, the Colorado above Lake Powell), so nothing above marks them.
   Where no river already reaches at least halfway up the valley, a main stem is drawn from the
   far end of the reservoir's longest arm to the dam. Checking all the reservoirs in pictures
   found 13 that had drained to dry valleys with no river at all before this.
4. **The floor.** The rest of the drained ground is real land copied from round the reservoir,
   in square patches about 3.6 km a side (24 pixels), from up to 40 km beyond the box
   (`FloorQuilt.cs`; the method is image quilting, after Efros and Freeman, 2001). The patches
   are laid row by row. For each one, 250 places are tried, and the one whose kinds of ground best
   match what is already beside it wins: the patches laid before it, and the real land along the
   old shore. Nearer land is a little preferred, and the winner is picked at random from the
   nearly best, so the same piece of land isn't copied over and over. Neighbouring patches
   overlap by 8 pixels, and the join runs along the line through the overlap where they disagree
   least, so it follows the edges of fields and woods rather than a straight line. Land with more
   than 1% water or 5% town isn't copied, so no lakes or towns appear in a valley. Every patch's
   offset goes into `patches.csv` beside the edited files, so the colour detail can be copied from
   the same place (see below).

   The first way tried was the mix of kinds along the shore laid out in patches shaped by smooth
   noise. It looked too smooth: real land changes kind at every scale, down to a single field,
   and two sizes of noise read as blobs. It's still used where there is no land to copy.

`allWater` drains every bit of water in the box with no river, for lakes that filled dry hollows:
Sarygamysh, filled from irrigation drains from 1962; the Aydar and Arnasay lakes (1969); Lake
Tharthar (1956); and the Toshka lakes (1998).

The Dnieper Reservoir, built in 1932, is listed as 1947: its dam was blown up in 1941 and again
in 1943, and it only refilled about 1947. Rybinsk, finished in 1947 but mostly full by 1946,
isn't listed, nor are reservoirs that drowned natural lakes (Smallwood, Caniapiscau, the La
Grande reservoirs, Bukhtarma with Lake Zaysan), whose old lakes would need drawing by hand.

**Checks.** Three things guard against draining the wrong water or leaving some behind:
- `keep` in the recipe lists water that was there in 1946 near the reservoirs: Rybinsk and the
  older Volga reservoirs, the old Aswan reservoir, Lake Mead, Fort Peck, Lake Hazar, and so on.
  A reservoir whose water joins one of them is left alone, with a warning to narrow its box; an
  `allWater` one leaves that body of water out.
- After each reservoir, the tool lists any body of water over 5 km² left within 2 km of it: an
  arm the reservoir didn't reach, the river below the dam, or a natural lake.
- `terrain eramap <worldcover folder> <edits folder> <out.png>` draws a world map of every change,
  20 pixels a degree (about 5 km), each pixel coloured by the kind of change most of its changed
  ground had, brighter the more changed: blue where land became water, red where water became
  land, magenta where towns went, green where farmland became woods, scrub or wetland, yellow
  where fields became grass, orange where ground became bare (the desert corrections). Unchanged
  land is grey. It also prints the km² of each kind. The map from 2026-12-02 is
  `docs/era_1946/changes_map.jpg`. It takes under a minute, and is the quickest way to see that
  nothing changed where it shouldn't have; for example, it showed the straight edges of the
  Virgin Lands and Columbia Basin boxes. The corrections now fade in from their edges and those two follow
  outlines, and the map was redrawn the same day.
- `terrain covermap <worldcover folder> <edits folder> <west,south,east,north> <out.png>` draws
  the land cover in a box, WorldCover on the left and the edited copy on the right, with a grid
  line every 0.1° (white every 0.5°): pink fields, red built-up, dark green trees, light green
  grass, beige bare ground, blue water. It's how the western delta's outline was traced, and how
  the lost delta villages and the forest patches in Bihar and round Shanghai were found.
- `terrain forestpatches <worldcover folder> <edits folder> <out.csv>` lists every block of a
  quarter of a degree that's still mostly fields but where fields or towns turned into trees, the
  most first: the round patches of forest that grow where HYDE's share is a little under all of
  it. It found the Chao Phraya plain and the Khorat bands.
- Setting `TNS_SHOW_REMOVED=1` before `terrain era --region ...` paints the fields the farmland
  step takes away in white (snow) instead of filling them, to see which fields it chose. Run the
  region again without it before baking.

On 2026-11-30 most came out at 75 to 105% of their area when full; reservoirs are rarely full,
and WorldCover saw them in 2021. Several Brazilian reservoirs (Sobradinho, Serra da Mesa, Furnas)
and Lake Powell came out at half to two thirds, because 2021 was a year of drought there; the
pictures showed them drained cleanly, with nothing left over. A cascade on one river, such as the Volga or the Dnieper, often
comes out as one: the water joins across a dam, the first reservoir takes the next one with it,
and both are drained either way. Some examples:

| Reservoir | Finished | Drained | Area when full |
| --- | --- | --- | --- |
| Kuybyshev (Volga) | 1957 | 6,555 km² | 6,450 km² |
| Volta | 1965 | 6,583 km² | 8,500 km² |
| Nasser | 1970 | 6,049 km² | 5,250 km² |
| Kariba | 1959 | 4,857 km² | 5,580 km² |
| Three Gorges | 2003 | 744 km² | 1,084 km² |

`docs/era_1946` has the Nile through Lake Nasser and the Volga and Kama round Kuybyshev before and
after.

**Carving the valleys.** The elevation data was measured with the water in, so a drained floor
was as flat as the reservoir. The era tool also writes `terrain-derived/valley_heights_1946`, a
GeoTIFF per reservoir that `base_earth.json` lays on top of its other sources:
- **The old shore:** at the reservoir's water level, the middle height ETOPO gives over it.
- **The river:** drops in a straight line from that level at the reservoir's far end to the
  river's level just below the dam (the low ground within 3 km of the dam, outside the
  reservoir), in proportion to how far up the valley it is.
- **Across the valley:** the ground climbs from the river to the shore, steeper near the river.

It's an informed guess, not the drowned valley: no gullies or terraces, just a slope from the
shore to the river. It's written only where it's right to:
- only on height cells that are mostly old reservoir;
- not on a cell measured above the water level, which is mostly valley side in a gorge narrower
  than a cell (the Three Gorges);
- not on lone cells;
- only on water measured within 15 m of the reservoir's level, so a river the reservoir joins below
  its dam keeps its real floor (Guri's water joins the Orinoco, which is 200 m lower).

The source stops at level 7, as fine as ETOPO, so the bake doesn't go a level deeper over the
whole box round each valley.

On 2026-12-01, 46 of the 58 were carved. The other 12, Kariba, Cahora Bassa and Lake Powell among
them, sit in gorges narrower than ETOPO's 460 m cells, so the ground below the dam measures as
high as the water and there's no drop to carve. In pictures with relief shading, the valleys
barely show, even at Guri, where the drop is 114 m. The flat floors hadn't shown much either: the
copied land cover and colour hide them. So the carving makes the heights more right more than it
changes how the map looks.

Testing it found two problems in the height bake, both fixed:
- **Smeared lone cells:** a sample between a valley cell and cells with no data took the valley
  cell's value, stretching it a whole cell sideways, which flattened a 704 m slope in the Three
  Gorges to 158 m. A sample now takes a value only when the cells with data carry at least half
  the blend. Rebaking the Alps and the southern Spanish coast with this changed nothing but a few
  samples at the box edge, by up to 6 m.
- **Out of bounds:** the read window could stop one pixel short at the edge of a small source,
  and the bake crashed.

### Shrinking towns

Towns were far smaller in 1946: most of the built-up land WorldCover saw in 2021 was fields,
woods or scrub then. `towns` in the recipe shrinks every town in the world (`TownShrink.cs`),
villages and cities differently:
1. **Village or city.** A built-up point belongs to a city if more than 4 km² is built within
   5 km of it and more than a quarter of the 3 km round it is built; otherwise it belongs to a
   village or small town. The second test keeps a crowd of villages, as in the Nile delta, the
   North China Plain or Java, from counting as one big city.
2. **Villages keep their core.** Each village point is ranked by how densely built the ground
   within 1.5 km of it is, against the densest point within 3 km (its own centre, not a city
   nearby), swayed by smooth noise about 1 km across so the kept core has an irregular outline.
   In each region, village points are kept from the top until the region's `villageShare` of
   village land is reached. Villages weren't the same in 1946: rural populations in Asia, Africa
   and Latin America have grown two to four times since 1950, and houses of mud, thatch or earth
   hardly show from above. So there villages keep about a third; in Europe and North America,
   where they were already of stone or brick and changed least, most of it.
3. **Cities shrink to their own share.** A city is a group of joined cells (each about 0.9 km)
   counted as city. In each, the cells are ranked by how near the middle they are (built-up
   density within 5 km against 30 km round, and within 12 km against 60 km), swayed by smooth
   noise about 3 km across for a ragged edge, and kept from the top until the region's
   `cityShare` of that city's own built land is reached. The cut-off falls halfway between the
   last cell kept and the first one not, so the kept cells come out whole, and finer noise (about
   1.3 km across) on each pixel's score makes the kept core's edge ragged rather than a rounded
   rectangle. The shares are rough: urban population about 1950 against 2020 (UN World Urbanization Prospects), divided by about 1.5, because towns
   were built more densely then. Western and central Europe's cities keep 35%, China's 5% and
   sub-Saharan Africa's 4%.
4. **Filling.** What's taken away becomes the countryside round it: pieces over about 0.9 km²
   are filled with patches copied from nearby, in about the same mix of farmland, woods and grass
   as the country round the town (a patch whose mix differs costs more), and smaller specks take
   the most common kind of ground beside them.

How it got there, checked on 14 cities and a stretch of rural Bihar:
- **One rank, one share for all built land:** the whole of a big city's core is built solid,
  so it all ranked like its centre, and modern Shanghai kept its whole core. Ranking at three
  sizes fixed that, but villages, ranked against the city centres round them, still vanished
  while big cities kept smooth blobs: Beijing kept about 30 km across.
- **One cut-off per region:** with a region's cities ranked together, the biggest, built solid
  over a wide core, kept far too much and smaller ones lost everything. Hence a share per city.
- **Village ranks tied:** a village built solid ranks 1 all over, so in sub-Saharan Africa the
  top rank alone was more than the region's share, and no village was kept at all, until the
  noise broke the ties.
- **Gaps filled with forest:** the first patch laid in a big gap set the kind for the rest of it,
  and round Beijing 70% of the old suburbs became forest on a plain that was farmland in 1946.
  Hence matching the country's mix.
- **Crowds of villages counted as a city:** in the Nile delta a village every kilometre or two
  puts more than 4 km² within 5 km of each, so the whole delta was one city that kept 7% of its
  built land, mostly in the biggest towns, and its thousands of villages vanished. Hence the
  test for solid building close round.
- **Small towns vanished:** a small town's score peaks in one cell, and scores are blended
  between cell centres, so with the cut-off right at that peak nothing was kept. Hence the
  cut-off halfway to the next cell.

`docs/era_1946/towns_1.jpg` and `towns_2.jpg` show ten cities, 2021 on the left and 1946 on the
right: Shanghai, Paris, London, Lagos, Delhi, Los Angeles, Tokyo, Cairo, Moscow and São Paulo.
The in-game views `ingame_towns_2021.jpg` and `ingame_towns_1946.jpg` show Cairo, São Paulo,
Moscow and Shanghai, and `ingame_2021.jpg` and `ingame_1946.jpg` the Aral Sea, Lake Nasser, the
Volga and Lake Chad. All were redrawn on 2026-12-01 after the last changes.

On 2026-12-01 the first version took 855,626 km² of the world's 1,080,600 km² of built-up land
back to countryside, in 1,922 of the 2,651 squares. With crowds of villages kept as villages, it
takes 744,772 km², in 1,869 squares. The shares are the place to tune.

The town pass reads the land cover after the lakes and reservoirs are done, works on many
squares at once, and writes its squares to a folder of their own until all are done, so none is
rewritten while another is being read. It ranks every square twice over: once to find each region's
cut-off, and once to take towns away. The first pass keeps its ranks for the built-up pixels
(about 42 million in the world, a few hundred MB), so the second doesn't work them out again.
`terrain era ... --no-towns` skips it, for trying out lakes and reservoirs quickly.

### Redoing only the later steps: --from

A run goes through four steps, each working on the result of the one before: lakes, reservoirs,
towns and farmland. A whole-world run keeps the result after the lakes and reservoirs and after the
towns in `worldcover_1946/steps/lakes` and `steps/towns` (about 730 MB together), and

```
terrain era recipes/era_1946.json --from farmland
```

starts from the kept towns result and redoes only the farmland, for the whole world. Use it after
changing the farmland settings or a hand correction. `--from towns` redoes the towns and the
farmland, after a change to the town settings. On 2026-12-02 `--from farmland` took 3 minutes 55
seconds against 12 minutes 34 for a whole run, and gave files byte for byte the same as the whole
run except in two squares on the Khorat plateau, where a test region run had just been made. A
region run updates its squares in the kept results too, so `--from` stays right after one. It
can't be combined with `--region`, and it needs one whole-world run first.

### Trying out a change in one place: --region

A whole-world run writes into `_next` folders beside its outputs and swaps them in only when
it has finished, so stopping one, or a crash, leaves the last good edits in place. The whole era run takes about 15 minutes. On 2026-12-01 that was 1.2 for the lakes and
reservoirs, 3.6 to rank the towns, 4.9 to take them away and fill the gaps, and 4.2 for the
farmland, almost all of it filling. Most of the time is the patch copying (FloorQuilt). To check
a change in one place:

```
terrain era recipes/era_1946.json --region 29.5,29.3,32.5,31.7
```

That redoes only the land cover squares the box touches, widened to every lake and reservoir it
touches (whole), and leaves the rest as the last run left it. Four squares round the Nile delta
took about 15 seconds. It's for checking, not for real bakes:
- **Town cut-offs:** the share of towns each region keeps is set across the whole region (all
  of North Africa and the Middle East, say), which a box can't see, so it uses the cut-offs the
  last whole-world run saved in `towns_cutoffs.txt`. If the town settings have changed since, run
  the whole world.
- **Not identical:** the towns and fields look up to 70 km round them, and see the land outside
  the box as the last run finished it, towns and fields already changed, where a whole-world run
  sees it partway through. The copied patches are drawn at random from donor land, which includes
  those squares, so the draws differ throughout the box. On 2026-12-01 a square round Cairo came
  out with 0.56% of its pixels different from the whole-world run's: equally good, not the same.

So run the whole world once before a real bake. `terrain covercompare <a.tif> <b.tif>` counts the
pixels two land cover files differ in, and how far from the edge they are.

### Farmland and pasture

About a quarter of the world's farmland was made after 1946: the Amazon and the Brazilian
cerrado, Borneo and Sumatra, the Kazakh steppe, irrigated desert. `farmland` in the recipe
(`FarmlandShrink.cs`) turns it back into wild land, guided by HYDE 3.3, the History Database of
the Global Environment (Klein Goldewijk and others, Utrecht University, CC BY 4.0). HYDE maps
cropland and grazing land on a 5 arc-minute grid (about 9 km) for each year. The 1940, 1950 and
2020 land use files are unzipped into `terrain-sources/hyde_3_3/<year>`, and 1946 is taken 60% of
the way from 1940 to 1950. 2020 stands for WorldCover's 2021. Reading the text grids takes several seconds
each, so the first run writes a binary copy of each under `terrain-derived/hyde_3_3` (`.f32`, 37 MB), which later runs
read instead, unless the text file has changed.

In each HYDE cell:
- **Fields:** the share of WorldCover's cropland that's kept is HYDE's cropland in 1946 against
  2020. Measuring the change in HYDE rather than comparing HYDE's areas with WorldCover's means
  the two needn't agree on what counts as a field.
- **Pasture:** what HYDE's pasture and converted rangeland (grazing land made from forest or
  scrub) gained since 1946 comes off WorldCover's grassland, which is where cleared forest grazed
  by cattle, most of the cleared Amazon, shows.

Which fields and pastures go is guessed:
- **Order:** each field gets a score, and the highest go first. It adds up, in order of weight:
  how far the field is from water (counted in full from 3 km away), since the oldest fields lie
  along rivers and the uplands between were cleared last; how far it is from a town of 1946 and
  how much wild land is within 3 km (each counted half; desert counts as wild land round fields,
  as fields in the desert are irrigated); and smooth noise at about 3 km and 0.8 km, so what goes
  has the ragged, patchy edge of real clearings. The distances are measured with diagonal steps on
  a 1 km grid and blended between grid points.
- **Frontier only where most fields are old:** where HYDE says at least half a cell's fields were
  already there in 1946, a field can only go if enough wild land is round it: none at 50% kept,
  rising to 30% of the ground within 3 km at 80% kept, so only a real frontier goes (the Nile
  delta's village groves don't count). Where most fields are new, there's no such rule.
- **Pasture:** measured against woods only, so natural steppe and prairie stay grassland.
- **No squares:** the cut-off is set in each cell and blended between cell centres, so no 9 km
  squares show.

What's taken away is filled with patches copied from nearby land that has little farmland on it
(at most 5%), and for pasture little grassland either (at most 25%), so the copies are wild land,
not other fields.

Getting the frontier right took four tries, checked on the Nile delta, Mato Grosso, Rondônia and
the Khorat plateau:
- **No frontier rule:** each cell lost its share of fields wherever they were. HYDE has the
  delta's cells growing since 1946 (mostly from desert reclaimed at its edges), so fields in the
  middle of the delta, farmed for thousands of years, went too, and the only land nearby with no
  fields to copy was desert.
- **A fixed 10% of wild land, or far from a town:** the delta's villages are ringed by palm
  groves and gardens, so the fields round every village counted as a frontier, and turned into
  rings of beige "trees". Far from a town didn't help either, as the town step keeps so few
  villages in North Africa that most of the delta was far from one.
- **A fixed 30%:** the delta was right, but the middles of the big clearings in Brazil were too
  far from any forest, and stayed. Hence a need that depends on HYDE.
- **A need from 15% kept upwards:** the forest came back in smooth bands along every river, the
  wrong way round. On the Khorat plateau in Thailand, where HYDE keeps 39%, the uplands were
  cleared to the last tree, so the only wild land left was the trees along rivers, and every
  removal had to be next to them. Raising the score for distance from water alone changed
  nothing, since only fields beside the trees could go at all; painting the removed fields white
  (`TNS_SHOW_REMOVED=1`) showed that. Hence the rule only where most fields are old, distance from
  water in the score, and the noise. Counted in square steps on the 1 km grid, the distances first
  left blocky plus signs of fields round each village, hence diagonal steps and blending.

**Land that was already full.** HYDE spreads a country's growth in fields over all its cells,
so it adds fields even where the land was already full in 1946. North Bihar, which HYDE has 72%
farmed in 1946, and Shandong, at 64%, came out with round patches of forest several km across in
the middle of fields farmed for centuries: the mango groves and orchards round their villages
counted as wild land, so the fields beside them looked like a frontier, and the groves were the
nearest land to copy. So where HYDE has 40% of a cell farmed in 1946, its kept share starts to
rise towards all of it, and from 60% all its fields are kept. Hand corrections still overrule
this, as HYDE also smears old farmland onto later frontiers (it has a Virgin Lands cell 52%
farmed in 1946).

On 2026-12-01 the first version turned 4.1 million km² of fields and 2.3 million km² of pasture
back into wild land, in 1,531 of the 2,651 land cover squares, and the whole era run took 11
minutes. `docs/era_1946/farmland.jpg` shows nine places, 2021 on the left and 1946 on the right
(redrawn after the corrections below):
- **Mato Grosso and Rondônia:** back to forest and cerrado, with a few scattered clearings.
- **France:** unchanged, as HYDE has as much farmland there in 1946 as now.
- **The Kazakh steppe and Sumatra:** look much the same, for different reasons. WorldCover calls
  most of the steppe's old fields grassland already, and oil palm plantations tree cover.
- **The western Nile delta:** desert again up to the old fields of Beheira.
- **North Bihar and central Java:** unchanged, as their fields are kept (see below).
- **The Khorat plateau:** village fields scattered through forest, where today it is nearly all
  fields.

The first run left squares of untouched fields about 9 km across in Brazil. HYDE's cells are
62.5 land cover pixels wide, and rounding that to 62 drifted the cells by up to a degree across
the world, so the step read HYDE where nothing had changed. Cells are now placed by their real
position.

**Settlements in restored land.** Where at least 60% of the farmland and pasture within 2 km of
a built-up point is being turned back to the wild, the point goes too: the farm towns of a
cleared frontier, like Rondônia's fishbone towns and the Virgin Lands' state farms, weren't there
before the fields were.

**Hand corrections.** HYDE builds its maps from national and provincial totals spread over a
coarse grid, so a country's old farmland gets smeared over land only ploughed later, and the
other way round. `corrections` in the recipe overrule it in a box: the share of today's fields
(`keepFields`) or grassland (`keepPasture`) that were already farmed in 1946, and with
`toDesert`, everything planted in the box (fields, orchards, gardens, fallow centre pivots) goes
back to bare desert. `keepPasture` is a share of the grassland WorldCover sees, not of HYDE's
count of pasture, which in the Amazon is smaller than the cleared grass; with none kept, all
grassland in the outline goes, natural grassland too, so the outline must keep clear of it.
A box only makes a straight edge, so a correction can also have an
`outline`, a list of `[longitude, latitude]` points inside the box. The shares fade in from
HYDE's own over about 25 km inside the outline (or the box, without one), with the width swayed
by noise, so no correction ends in a ruled line. `fadeKm` sets a correction's own fade, which
also wanders on a scale of a few hundred km, between the outline and a whole fade inside it: the
Amazon's 25 km fade, along outline sides hundreds of km long through land cleared since 1946,
still showed as ruler-straight forest edges across Mato Grosso and Tocantins, and 50 km does
not. `toDesert` takes its outline pixel by pixel,
with an edge that wanders between 0 and 4 km. With `fillKind: "wetland"` (and no shares), the fields HYDE takes away inside the outline
become marsh, with patches of salt flat and a few pools from smooth noise, instead of copies of
the land nearby: the northern Nile delta's nearest land without fields was desert and beach sand,
so its drained marshes had come back bare. A share that switched on at the edge left the
Virgin Lands as a band with straight edges at 49.5° N and 54.5° N, and the Columbia Basin as a
rectangle, on the change map. For example, the
western delta's outline runs from Amreya past Abu el-Matamir to Kom Hamada and then along the
Rosetta branch to Giza, the edge of the old fields of Beheira. The shares are rough, from what's
known of each place's history:

| Box | Today's fields kept | Why |
| --- | --- | --- |
| Virgin Lands, northern Kazakhstan (outline) | 25% | About 25 million hectares of steppe ploughed from 1954 to 1960; HYDE kept three quarters |
| Virgin Lands, Kulunda and Altai steppe | 45% | The Russian side, settled and partly farmed from the 1890s |
| Sanjiang plain, Heilongjiang | 15% | The Great Northern Wilderness, drained and ploughed by state farms from the 1950s |
| Hungry Steppe and Karshi Steppe, Uzbekistan | 20% | Irrigated for cotton from 1956 and the 1970s |
| Indira Gandhi Canal, Thar Desert | 15% | Water reached the Thar from the 1960s |
| Kufra, Libya, and East Owainat, Egypt | none, to desert | Centre-pivot fields from the 1970s and 1990s |
| Western Nile delta desert | none, to desert | Reclaimed from 1953 (Tahrir, Nubaria, Sadat City), mostly as orchards; an outline follows the edge of the old delta |
| Northern Nile delta marshes (outline) | HYDE's, filled as marsh | Salt marsh until drained from the 1950s; `fillKind: wetland` |
| Amazon arc of deforestation (outline, `fadeKm` 50) | none, fields or grassland | Unbroken forest in 1946; HYDE counted less pasture than the cleared grass WorldCover sees. The outline runs a little outside the forest's edge, into the cerrado: to about 13.3° S in Mato Grosso, up the west bank of the Araguaia (Bananal Island stays out) and over to the Tocantins along about 8° S, north of Araguaína, and western Maranhão. North of Araguaína the land between the two rivers was cleared after the Belém–Brasília highway opened in 1960; the cerrado south of it and east of the Tocantins stays out |
| Southern Roraima settlements (`fadeKm` 12) | none, fields or grassland | Fishbone road settlements from the 1970s; the savanna round Boa Vista and the campinarana along the Rio Branco are natural and stay outside |
| Saudi Arabian plateau | 10% | Centre-pivot wheat from the 1980s; the old oases were small |
| Shihezi and the Manas plain, Xinjiang | 30% | Farmed by the army's state farms from 1950; HYDE has the plain 47% farmed in 1946 |
| Thal desert, Pakistan (outline) | 25% | Watered by the Thal canals from 1949 |
| Java | all | About two thirds farmed by 1940 and no more since, but HYDE has 40% then against over 90% now |
| Chao Phraya plain, Thailand | all | Rice from end to end by the 1900s; HYDE has 30% then against 70% now |
| North China Plain | all | Farmed for thousands of years; HYDE kept a little under all of it, and those fields came back as forest copied from the hills round Beijing |
| Yangtze delta, Red River delta and Sichuan basin | all | Farmed for centuries; HYDE has 30 to 40% then, and round patches of forest grew on Chongming Island and round Shanghai. Keeping 95% still took the fields beside tree plantations, as round patches |
| Western Australian wheatbelt | 80% | Mostly cleared by the 1930s, though HYDE took back almost all of it |
| Esperance, Western Australia | 10% | Cleared in the 1950s and 1960s |
| Columbia Basin, Washington (outline) | 50% | Irrigated from 1952; the dryland wheat round it was older |

Checked in pictures: East Owainat, Kufra and the western delta come back as clean desert, the
Sanjiang plain and Esperance as wetland and bush, and the wheatbelt keeps its fields. In the
Kazakh steppe the change hardly shows from above, because WorldCover already calls many of its
fields grassland (many were abandoned after 1991), and steppe grass and stubble look alike. The
Hungry Steppe first came back blotchy, from bright patches of bare ground copied again and again
among the grass; see "The colour detail of changed places" for the fix.

### The colour detail of changed places

The satellite picture still shows 2021 wherever the ground was changed: a dry lake bed under a
refilled lake, water where a reservoir was drained, a clearing where forest came back. A picture
pixel counts as changed if a quarter of the ground under it changed, or any of it to or from
water; below that, its own picture still fits. In a changed pixel:
- **Copied pattern:** where its land was copied from nearby (`patches.csv`), it takes the light
  and dark of the picture there, against that patch's own average, blending across joins over
  about 1 km. Only from the 500 m picture: in the 2 km one a patch is two pixels across.
- **Copied chunks:** otherwise, chunks of 4 by 4 picture pixels take the light and dark of
  unchanged land of the same kind within about 60 km, against that chunk's own average, so a
  large restored area has texture rather than a flat average.
- **Brightness:** over all of that, the average detail of the unchanged land of its own kind
  within about 20 km, and where there's little of its kind in reach (the middle of a big clearing
  turned back to forest), the typical detail of that kind over the whole tile and its margin, a
  few hundred km.

The pattern alone is copied, not the brightness, because on plain ground, such as Sarygamysh's
dry salt bed, one copy was lit brighter than the next and the floor came out in squares. The
chunks first copied their values outright, and the new desert west of the Nile delta came out as
a grid of soft squares 2 km across, one for each chunk.

- **Pattern contrast:** a copied pattern makes a pixel at most a quarter darker or a third lighter
  than its patch's average (it was 0.25 to 4 times). In the Hungry Steppe, with few places
  nearby free of fields, the same few were copied again and again, and their bright spots of salt
  and bare ground repeated as blotches every few km.
- **Restored forest in the colour of the untouched forest round it:** in each blend block, each
  colour channel of the restored forest, as the game draws it (the colour of forest at the place
  times the detail), is scaled by the average of the untouched forest round it (over about 180 km)
  over the average of the restored forest round it (about 45 km), keeping its own light and dark.
  Both are worked out on a grid of 16-pixel cells aligned to the world and blurred, so blend blocks
  side by side agree along their join: one target per block left straight seams in Pará. In Rondônia the forest left nearby is
  pale, yellowish regrowth among clearings in the 2004 picture, and the restored forest came out
  30 to 50% lighter than the untouched forest on either side. Matching only its brightness made it
  dark olive, hence each channel. Forest pixels where less than a quarter of the ground changed
  keep their own picture, and along the old fishbone roads the 2004 picture shows clearings,
  which lined up as rows of pale dots; those, and any restored pixel, are kept to at most a fifth
  above the untouched forest.

Ways tried first and dropped:
- Evening out the 5 to 100 km band of the detail where the terrain and the land cover don't
  explain it (`detailEvenOut` and `detailKeep` in the recipe, off), to hide the seams between the
  satellite passes Blue Marble is stitched from. A seam is a sharp step, whose edge lies in the
  fine detail that was kept, so the line stayed while the land either side blurred, and where
  there were no seams (the Congo) it flattened real variation. The seams are in the source
  picture: `terrain picture recipes/base_surface.json w,s,e,n out.png [--sharp] [--contrast 3]`
  crops the raw 2 km or 500 m picture to check.
- Spreading the neighbours' detail inwards smeared into streaks across a wide valley.
- Mirroring the land beside it across the old shore made fans, wherever the mirror image fell on
  other changed ground.
- No detail at all looked browner and flatter than the fields round it.
- An average over a fixed number of pixels gave seams, because that's 5 km in the sharp tiles
  and 20 km in the coarse ones; it's now a fixed distance.
- An average over all the land round, of any kind, made restored forest lighter than the forest
  next to it, as the pale fields round it counted too.
- Counting any change at all as a changed pixel left whole regions of the 2 km picture (all of
  Rondônia, with a clearing somewhere in every pixel) with no unchanged land to copy from, and
  they came out as a flat, pale haze.

**The colour of each kind of ground** is still measured from the unedited WorldCover and the 2004
Blue Marble picture, which also made restored forest pale: in Rondônia and Mato Grosso, much of
what WorldCover calls forest in 2021 was cleared in the 2004 picture. Where the forest measured
nearby comes out more than 15% brighter than the forest over about 180 km, it's brought back to
that (`ColourTable.cs`). The old colours are kept in `surface_colours_before_forest_fix.bin`.

`docs/era_1946/guri_*.jpg` shows the copied savanna and forest of the drained Guri reservoir in
Venezuela.

### Putting it into the game

The surface recipe has the two lines, so a whole-world ground bake (`terrain surface
recipes/base_surface.json --clean`) puts the 1946 changes in, and `--update` over a box rebakes
part of it after a change there. The heights take the carved valleys the same way (`terrain bake
recipes/base_earth.json --update ...`).

## Baking only what changed

After a change, run

```
powershell -File tools/terrain/bake_changed.ps1
```

It runs three steps, each redoing only what changed since the last bake and doing nothing if
nothing did:
1. **`terrain era ... --changed`** compares `era_1946.json` with the copy the last run kept
   (`worldcover_1946/recipe_last.json`), item by item. A changed, added or removed lake,
   reservoir, keep point or hand correction is redone as a region run over its squares. Changed
   town settings are redone with `--from towns`, changed farmland settings with `--from farmland`.
   A different year or different sources need a whole run.
2. **`terrain bake ... --changed`** finds the height sources that changed (in practice, the
   drained valleys) and updates the height pack over them.
3. **`terrain surface ... --changed`** finds the land cover, lake levels, copied patches and height
   tiles that changed and updates the ground packs over them, half a degree wider, as the colour
   detail of a changed place is averaged from the land round it.

Each bake writes down what it was made from in `inputs.txt` in its pack (`cover` for the ground,
`terrain` for the heights): every input file, a fingerprint of it, and the box of ground it
covers. The fingerprint is the file's size, time and a hash of its contents, and the contents are
read only when the size or time differ from the last record. A whole-world era run writes every
file again, mostly with the same contents, and those count as unchanged, while the 10 GB of
height sources that never change aren't read at all. Checking everything took 5 seconds on
2026-12-02. An input that applies everywhere (a recipe's own settings, the colour table, the square
lists) has no box. If one changes, the step stops and names the full bake that's needed.

On 2026-12-02 adding the North China Plain correction took 1 minute 46 seconds through all three
steps: the era redid 23 squares, the heights had nothing to do, and the ground updated 0.5% of the
world. A whole era run and a full ground bake together took about 28 minutes.

To start keeping records for packs that already match their inputs, without baking, use `--record`
instead of `--changed` on any of the three. Full bakes and whole era runs write them anyway. A
plain `--update` doesn't, so after one `--changed` may redo that place again, which does no harm.

A region run isn't exactly what a whole-world run gives near the region's edge (see "Trying out
a change in one place"), so before a release, run the whole thing once: `terrain era
recipes/era_1946.json`, then `terrain surface recipes/base_surface.json --clean`.

## How the bakes were made faster

Measured on 2026-12-02 with timers in the code (`TNS_PROFILE=1` before any command prints them),
over the whole world:

| Step | Before | After |
| --- | --- | --- |
| Whole era run | 13 min 9 s | 9 min 53 s |
| Ground bake: land cover, colour and water | 11.3 min | 11.0 min |
| Ground bake: colour detail | 16 to 18 min | 6.8 min |

What changed:
- **The colour detail's blend.** The colour of a changed place is averaged from the land up to
  about 60 km round it. Each tile used to blend a window reaching that far round it, about seven
  times the tile, so every pixel was blended again for each of the six to nine tiles whose windows
  covered it. Now the picture is blended in blocks of 512 pixels, each once, shared by the tiles
  over it, and the averages are worked out on a grid four pixels across and blended back, as
  they're smooth over tens of km. The blend went from about 2,000 thread-seconds to under 300.
- **Waiting on locks.** The satellite picture and the land cover are read through caches shared
  by all threads, behind a lock, and they were asked for every pixel (three times, once for each
  colour band) or every row. With 14 threads, most of the time went on waiting: a block of 64 by 64
  picture pixels took 24 ms in a full bake and 1.7 ms in a small update with few threads busy. Each
  thread now keeps the last few blocks it used, and land cover is read block by block.
- **Leftovers and wasted work in the era run.** The town ranking still worked out a 15 km peak
  density from an earlier method, though nothing used it: it was the biggest filter in the step.
  The land mix of a place a patch might be copied from came from 11 full-size counting tables for
  every fill (about 290 MB each time); it now comes from a grid of 4-pixel cells. The box blurs
  and the largest-value filter walk memory row by row instead of down columns, and a candidate
  patch stops being scored once it can no longer be chosen.

The town and patch changes move the result slightly: a town's gap may be filled with slightly
different patches. The colour detail's blend differs by a little in each pixel. Both looked the same
in the game at 1080p (Beijing, Cairo, Rondônia) and on the change map. The other changes give the
same bytes as before.

The copied-patch list (`patches.csv`) also used to differ a little from run to run: where a
24-pixel block lay across the edge of two squares, both squares' fills recorded it, and whichever
thread finished last won. Such a block now belongs to the square holding its top-left corner.

## Modding the terrain

The game loads `data/base/terrain` first, then `mods/<name>/terrain` for each mod, in order of
name. A tile in a later pack replaces the same tile in an earlier one, so a mod only needs to ship
the tiles it changes. Where a mod stops, the base stops too: a mod tile with none of the mod's own
finer tiles below it hides the base's finer tiles beneath, so zooming in never brings the old
ground back (docs/terrain.md, "8. Modding", also covers repainting the land cover and colours).

To reshape a region:

1. Export it: `terrain export ../../data/base/terrain alps.tif 5 43 17 49`
2. Edit `alps.tif` in any program that handles 32-bit float TIFFs, such as QGIS, GIMP, Krita or
   Photoshop. The pixel values are heights in metres.
3. Write a recipe that lays your edit over the base pack and only rebuilds that box (the export
   prints the exact `onlyBounds` to use):

   ```json
   {
     "name": "Taller Alps",
     "output": "../../../mods/taller_alps/terrain",
     "minElevationM": 0,
     "onlyBounds": [5, 43, 17, 49],
     "sources": [
       { "pack": "../../../data/base/terrain" },
       { "path": "alps.tif" }
     ]
   }
   ```

4. Bake it: `terrain bake taller_alps.json`. Start the game and it will use the mod's tiles.

A whole new world works the same way: give `bake` a single height image covering
`[-180, -90, 180, 90]` and write the result to a mod folder, or over the base pack.

## Finding bland ground

`terrain bland` scores every 1° square of land the way the game draws it at the closest zoom: how
much of a 20 km patch looks like a smooth wash at a 2 km scale. With `--patches 3`, it measures a 3
by 3 grid of those patches across the square instead of just one at the centre, and counts how many
are bland and how many of those the 500 m picture fixes. `--detail-level 6` judges the map with no
detail deeper than level 6, the way it looks without the sharp detail, so squares that already have
it aren't dropped for looking fine. For the bland squares, it also measures what better data would
add: relief that ETOPO's own heights have at fine scales (dunes, rocky plateaus), and fine colour
from the 500 m Blue Marble wherever that's been downloaded. `terrain blandmap` draws the result (see
`docs/bland_survey`). The base packs use it for these lists:

- `lists/relief_squares_all.csv`: bland open ground with hidden relief. ETOPO goes one level finer
  there (`squares` on a source in `base_earth.json`).
- `lists/relief_squares.txt`: the strongest of those, fetched from Copernicus 90 m with
  `download_copernicus90.ps1 -List`.
- `lists/detail_fine_squares.csv`: squares where at least 2 of the 9 patches are bland and the
  500 m picture makes them less smooth (`blandmap --min-patches 2 --list`, from
  `docs/bland_survey/bland_survey_squares.csv`). The detail tiles use the 500 m picture there, down
  to level 8 (`detailFineSquares` in `base_surface.json`). The first survey only looked at the
  centre patch, so a river or a field there decided the whole square. Now there are 2,083 squares,
  against 1,484 before, and 344 of the old ones were only bland in that one patch.
- `lists/open_squares.csv`: open ground that isn't mountains, picked from the survey's kind of
  ground and shading (`make_open_squares.ps1`). The colour and detail go deeper there
  (`openSquares` in `base_surface.json`; see "More distant colour and detail").
- `lists/fill_squares.csv`: whole forest regions that the lists already reach into, plus gaps in
  them (`make_fill_squares.ps1`, `detailFillSquares`). Run it again after changing either of the
  lists above.

Run the survey again after changing the packs, to see what's still bland.

## Close-up ground textures

Up close, each kind of ground gets a texture cut from a real satellite picture of a typical place
(decision 16 in `docs/terrain.md` explains why, and how it looks). Making them takes four steps,
all run from this folder, and you only need to rerun a step when its input changes.

**1. Choose where to cut each sample.** A texture gets laid over every place of its kind, so its
sample has to be plain, typical ground. A single lake or town in it would show up on every steppe or
every field in the world. `sample_sites.csv` lists a typical place for each sample, for example
`grass_kazakh,48.5,69.5,3,` (the Kazakh steppe, searched up to 3° around it). Then run:

```
dotnet TerrainTool/bin/Release/net10.0/terrain.dll samplepick ../../../terrain-sources/worldcover_160m sample_sites.csv sample_windows.csv
```

It looks at the land cover map around each place and picks the plainest 88 km square. It prints
what it found, like this:

```
grass_kazakh  47.70  71.80  belongs 99.8% (least part 99.7%)  grass alone 99.8%  water 0.00%  built 0.00%  towns 0  lakes 0
```

- **belongs:** how much of the square is that kind of ground, or a kind that looks the same from
  above (grass among fields, grass among bushes, bushes in grassland).
- **least part:** the same thing for the worst of its 16 parts (4 by 4), so a square that's all
  farmland on one side and all forest on the other scores badly.
- **water** and **built:** these can be at most 0.15% and 5%. Built-up is allowed more, because the
  map counts every village and road as built-up, and that's 1 to 3% of most farmland.
- **towns** and **lakes:** 2 km patches that are mostly buildings or mostly water. Each one lowers
  the score, so the square with the fewest wins.

A sixth column in `sample_sites.csv` raises the water limit for one place (Thailand's rice country
has ponds everywhere), and a search radius of 0 fixes a place by hand, so the search only measures
it.

The land cover map is coarse (160 m), so **look at every square** before you use it. Six of the
search's first picks had something in them that would repeat (strips of forest, woods, a canal,
canyons, mine scars) and were fixed by hand; the list is in decision 16.

**2. Download the samples.** `download_s2_windows.ps1` reads each square in `sample_windows.csv`
from ESA's WorldCover Sentinel-2 picture of 2021 (it's public, no account needed) into
`terrain-sources/sentinel2_samples_88km`. Each one is 1024 by 1024 pixels, about 86 m a pixel,
about 6 MB, and takes about two minutes. A square crosses several of the picture's 1° files, so
each file's part is read on its own at the right size and the parts are joined together on your
computer. (Reading them as one joined file made GDAL read the full 10 m picture, which was many
times slower.)

The older, smaller samples (44 km, about 43 m a pixel) come from `download_s2_samples.ps1` into
`terrain-sources/sentinel2_samples`. Only wetland still uses one. The desert samples there are just
being kept in case the desert textures are switched back on; deserts don't have a texture now.

**3. Make the textures.** `make_ground_textures.ps1` turns the samples into
`data/base/ground/<kind>.png` using `terrain groundtex`. For each sample, it:
- keeps only the fine light and dark, by dividing the picture by a copy of itself blurred over
  500 m (`--blur-m`). A field 15% brighter than its surroundings comes out as 1.15, and a whole
  valley that's a bit greener comes out as 1;
- keeps half of the colour of that light and dark (`--chroma 0.5`), so a reddish field stays a
  little reddish;
- tones down standout spots (`--soften 2.5`): any light or dark much stronger than the sample's
  usual variation gets eased back. In the Kazakh sample, for example, ordinary ground varies by
  about ±8%, and a white salt pan 80% brighter than its surroundings comes out only about 20%
  brighter. Set it to 0 to turn this off;
- scales it so it averages exactly 1, which means the texture never changes the map's colour.

Each kind uses its large sample if it has one, and the small one if not. `-Pick` says which sample
each kind uses (`kind=none` gives it no texture, which is how deserts get `bare=none`). The script
also writes `data/base/ground/sizes.txt`, which says how much ground each kind's texture covers
(`crop 88`, `wetland 44`); the game reads that.

If the script says a file is in use, wait a few seconds and run it again. Something, like the Godot
editor re-importing a texture that just changed, can hold on to a file for a moment.

**4. Regional versions.** `make_ground_regions.ps1` writes `data/base/ground/regions.png` and
`regions.txt`: one pixel per 1° square, saying which region it's in (there are 10, roughly
continents) and which zone (the northern forest belt, north of 52° N). Then
`make_ground_textures.ps1 -Regional "crop_europe=crop_beauce,..."` copies the chosen samples'
textures to `data/base/ground/regional/<kind>_<region>.png`. For example, `crop_europe=crop_beauce`
means farmland in Europe uses the texture made from the Beauce sample. The script's default list is
the table in decision 16. A regional version has to be the same size as its kind's standard texture,
and the script leaves out any that aren't. `groundtex --all <folder>` makes every sample into a
texture named after it, and that's where the regional ones are copied from.

**Check the result.** `draw_ground_textures.ps1` draws `docs/ground_textures/textures_and_sources.png`
(each texture next to its sample, with the place and size) and `regions_map.png` (the region map in
colour). In the game, press **P** to turn the textures on and off and compare.
