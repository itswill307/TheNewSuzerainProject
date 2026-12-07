# How the terrain was made

Documentation for the terrain tools is at `tools/terrain/README.md`.

Overview:

```
 raw data     (../terrain-sources/: downloaded once, used only for baking, not shipped)
     │
     │   terrain era      recipes/era_1946.json       → the land cover of 1946, drained valleys   about 15 min
     │   terrain bake     recipes/base_earth.json     → heights                                 about 18 min
     │   surface bake     recipes/base_surface.json   → kind of ground, water, colour, detail   about 30 min
     ▼
 baked tiles  (data/base/: shipped with the game, 2.7 GB)
     │
     │   the game loads data/base, then each mod in mods/ on top
     ▼
 the game picks the tiles the camera needs and draws them
```

## The raw data sources

The raw data sources were downloaded into `terrain-sources/` which is next to `tns-godot/`. They were only used when the terrain tool
baked the map, and they never are shipped with the game (the folder is git ignored too). The download
scripts are kept in `tools/terrain`. The credits that the licenses asked for went into `CREDITS.md`.

| Source | Description | Resolution | Use | Comments | Download script and folder |
| --- | --- | --- | --- | --- | --- |
| **NOAA ETOPO 2022** | The height of every point on Earth, including the sea floor, from the US National Oceanic and Atmospheric Administration. The "ice surface" version was used, so the Greenland and Antarctica measurements were from the top of the ice rather than the rock underneath.<br>**License**: Public domain. | A point every 463 m (15 arc-seconds), in 288 files that each cover a 15° by 15° area. | The heights of the whole world down to level 7 (611 m), plus level 8 in dune seas and rocky plateaus. Its sea depths also told the game how dark to make the sea and decided what was land and what was sea wherever WorldCover had no data. | Anything below sea level was raised to 0 m in the height pack in order to keep the minimum sea level at 0 m. | `download_etopo2022.ps1`<br>**Folder**: `etopo2022_15s`, 4.9 GB |
| **Copernicus GLO-90** | A much sharper height map made from the TanDEM-X radar satellites by the EU's Copernicus programme.<br>**License**: Free to use with a credit line. | A point every 92 m (3 arc-seconds), one file covers a 1° by 1° square. | The finest heights (level 9, 153 m), but only in 2,619 squares: the 2,000 steepest places in the world (found by `terrain rugged`, so the Alps, the Himalaya, the Andes and so on), and 632 squares of dunes and rock with lots of hidden relief (found by `terrain bland`, like the Namib dunes). | Treetops and buildings are included in the heights, but at 92 m it is negligible. | `download_copernicus90.ps1 -List <list>` which only fetches the squares on the list<br>**Folder**: `copernicus_glo90`, 9.8 GB |
| **ESA WorldCover 2021** | A map from the European Space Agency that said what every 10 m of land was: tree, shrub, grass, crop, built-up, bare, snow and ice, water, wetland, mangrove or moss. It was made from the Sentinel-1 and Sentinel-2 satellites in 2021.<br>**License**: CC BY 4.0, credit required. | Each file covers a 3° by 3° area and has different resolutions starting from 10 m. The "160 m" copy was used but is really 148 m. | 2,651 files, which cover all land masses, are used in the land cover pack, the water pack (coasts, lakes and rivers), the distant colour pack (the mix of kinds of ground at each point), measuring the colour of each kind of ground, and the search for ground texture samples (`terrain samplepick`). | No data in Antarctica, the open sea, and above 82.8° N. Sand seas, rock plateaus, gravel plains, and salt flats are all categorized as "bare" which is why more detail was added to deserts. It showed 2021, so the map used an edited copy for 1946 (decisions 17 to 24), in `worldcover_1946`. | `download_worldcover.ps1` (needs GDAL)<br>**Folder**: `worldcover_160m`, 1 GB |
| **HYDE 3.3** | The History Database of the Global Environment from Utrecht University (Klein Goldewijk and others): how much cropland and grazing land there was, decade by decade, back to 10,000 BC.<br>**License**: CC BY 4.0, credit required. | One value every 5 arc-minutes (about 9 km), for each kind of land use and each year; each year is a 55 MB zip of text grids. | How much of today's farmland existed in 1946 (decision 23): the 1940, 1950 and 2020 grids of cropland, pasture and converted rangeland. | Its maps spread national totals over a grid, so a single cell could be far off; hand corrections overruled it where the history was well known (decision 24). The first run writes binary copies under `terrain-derived/hyde_3_3` (`.f32`, 37 MB per grid), which later runs read in a moment. | Downloaded by hand from the Utrecht University data repository: `1940AD_lu.zip`, `1950AD_lu.zip` and `2020AD_lu.zip`, unzipped into a folder per year.<br>**Folder**: `hyde_3_3`, 170 MB of zips plus the grids |
| **Natural Earth glaciers** | Outlines of the world's glaciers and ice caps from the  Natural Earth map data.<br>**License**: Public domain. | The highest scale is 1:10 million or 1 cm to 100 km which was used. | Filling in the far north, beyond 82.8° N, where WorldCover had nothing (e.g. the north coasts of Greenland and Ellesmere Island). Inside an outline became ice, outside became bare ground. | `make_arctic_cover.ps1` turns the outlines into files matching WorldCover's format in `terrain-derived/worldcover_arctic` (0.4 MB). The outlines are rougher than WorldCover, but anyone rarely zooms in that far north. | [ne_10m_glaciated_areas.zip](https://naciscdn.org/naturalearth/10m/physical/ne_10m_glaciated_areas.zip) (1.6 MB), unzipped.<br>**Folder**: `natural_earth`, 6 MB |
| **NASA Blue Marble, July 2004** | A cloud-free picture of the whole Earth which NASA stitched together from a month of MODIS satellite photos.<br>**License**: Public domain. | There are two versions: the "2 km" one is 1.85 km a pixel and comes as a single picture of 21,600 by 10,800, and the "500 m" one is 463 m a pixel which is organized in eight tiles of 21,600 by 21,600. | The colour of each kind of ground, place by place (`cover_colours.png`). The tool averaged the 2 km picture over about 30 km for each kind, which is how Saharan sand ended up redder than Arabian sand. It also fed the colour detail pack: the 2 km picture everywhere, and the sharper 500 m one wherever the map looked bland up close. | It shows July everywhere, so summer in the north and winter in the south. It has shadows on the mountains which would have fought with the game's own lighting, so the colors averaged them away and the detail faded out on steep slopes. North of about 79.5° N it was plain white, so the detail faded out there too. | The 2 km picture was moved over from the Unity project and it is also available from NASA. The 500 m one: `download_bluemarble500.ps1` (needs GDAL).<br>**Folders**: `bluemarble_2km`, 124 MB; `terrain-sources/bluemarble_500m` for the JPEGs and `terrain-derived/bluemarble_500m` for the GeoTIFFs |
| **ESA WorldCover Sentinel-2 picture, 2021** | The cloud-free color picture of the land that WorldCover is made from. It is sharp enough to see individual fields.<br>**License**: CC BY 4.0, credit required. | 10 m, but only small squares were ever read from it: 88 km squares at 1024 by 1024 pixels (86 m a pixel), and some older 44 km ones (43 m a pixel). | The close-up ground textures. There were 17 squares of 88 km, one per texture, and 39 older 44 km squares, of which only the wetland texture still used one. | The 88 km squares were picked by `terrain samplepick` as the plainest ground of each kind, then checked by eye. The 44 km desert squares were kept in case desert textures ever came back. | The 88 km squares: `download_s2_windows.ps1`. The 44 km ones: `download_s2_samples.ps1` (both need GDAL).<br>**Folders**: `sentinel2_samples_88km`, 160 MB; `sentinel2_samples`, 360 MB |

## The packs

The terrain tool baked the raw data into five **packs**. A pack was a folder of tiles in
`data/base`, and the five together came to about 2.7 GB, which is what shipped with the game.
Each pack held one kind of information, and the game read all five for every point it drew ("How
the packs were combined" in section 1 explains how they fitted together). Every pack folder also
got a `pack.json`, recording how it was baked, and a `decisions.csv`, recording why each tile was
kept or left out. Those two were for people; the game never read them.

| Pack | What it did | What it was made from | Levels | An example | Good to know | Size |
| --- | --- | --- | --- | --- | --- | --- |
| **Heights** (`terrain`) | Raised the mountains when the map folded into a globe, and drove the slope shading that made hills look 3D at every zoom. | ETOPO everywhere down to level 7, ETOPO again at level 8 in dune seas and rocky plateaus, and Copernicus at level 9 in its 2,619 squares. Where more than one had data, the sharper one won. The recipe was `recipes/base_earth.json`. | 0 to 9, so down to a point every 153 m | The slopes of the Matterhorn came from Copernicus at 153 m, while the flat Russian plain stopped at a coarser level, because finer tiles there would have looked exactly the same. | A finer tile was only stored where its slopes looked noticeably different from the coarser one above it (decision 1). Heights were rounded to the nearest 2 m, and anything below sea level was raised to 0. | 1.18 GB |
| **Land cover** (`cover`) | Up close, told the game what each point of land was, so it could draw each kind in its own colour with clean, sharp edges: forest edges, snowlines, towns. It also decided which ground texture went where. | WorldCover: each point took whichever kind of ground was most common among the WorldCover pixels under it, from the 1946 copy wherever there was one (decision 17). North of 82.8° N it used the Natural Earth glaciers instead, and Antarctica was simply snow. The recipe was `recipes/base_surface.json`. | 7 and 8 everywhere (611 m and 305 m), and 9 (153 m) in hilly and mountainous country, one level finer than the heights there | On a mountainside, the patches of forest, meadow, rock and snow were smaller than the slopes they sat on, so the land cover went one level deeper than the heights in mountains. | From further out the game drew the distant colour instead. The folder also held `cover_colours.png`, the colour of each kind of ground all around the world: eleven world maps of 720 by 360 stacked on top of each other (tree, shrub, grass, crop, built, bare, snow, water, wetland, mangrove, moss). It was the easiest file to repaint in a mod: making the "crop" map more yellow turned every field in the world more yellow. | 415 MB |
| **Water** (`water`) | Drew the coastlines, lakes and rivers. | WorldCover's water, plus ETOPO's heights to decide land or sea wherever WorldCover had no data (the open sea, Antarctica and the far north). | 0 to 9 | Each point stored how much of the ground around it was water. A point on a beach that was 60% water counted as sea, and the coast was drawn exactly where the water crossed the halfway mark. That kept it sharp at every zoom instead of turning into blocky pixels (decision 10). | A finer tile was only stored where it would move the coast by more than 1 km². | 331 MB |
| **Distant colour** (`surface`) | The colour of the land when zoomed out, and the colour of the sea at every zoom. | The mix of kinds of ground under each point (from WorldCover), painted with the colours in `cover_colours.png` (from Blue Marble). The sea's shade came from how deep it was in ETOPO, and any water more than 25 m above sea level was treated as a lake. | 0 to 6 (down to 1.2 km), and 7 (611 m) on open ground that wasn't mountains (`open_squares.csv`) | A point that was 70% forest and 30% grass got 70% of the forest colour and 30% of the grass colour. | Not a single pixel of satellite photo was copied in. That meant a big area of one kind, like a desert that was all "bare", came out as one flat colour. The colour detail was what brought the variety back. | 153 MB |
| **Colour detail** (`detail`) | Brought back the variety inside one kind of ground, both near and far: the Sahara's dark rock plateaus and red sand seas, or the lighter and darker patches of a forest. | The real Blue Marble colour divided by the colour the land cover said should be there. What was stored was a multiplier close to 1 for each of red, green and blue. | 0 to 6 everywhere (from the 2 km picture), and down to 8 (305 m) from the 500 m picture where the map looked bland up close (`detail_fine_squares.csv`), on open ground (`open_squares.csv`) and across whole rainforests (`fill_squares.csv`) | Over a dark rock plateau that was only 60% as bright as the sand colour predicted, the detail was 0.6. The game multiplied the sand colour by 0.6 and the plateau was dark again. | It faded away on steep slopes, where Blue Marble's own shadows were, and north of 79.5° N, where Blue Marble was plain white. It was never drawn on its own, only multiplied onto the land colour. | 655 MB |
| **Ground textures** (`data/base/ground`, not really a pack) | Up close, added the fine light and dark of real ground: field edges, gullies, the crowns of trees. | The Sentinel-2 picture: one 88 km square of a typical place for each texture (44 km for wetland). | They weren't tiles: there were 5 standard and 14 regional pictures, each 1024 by 1024, laid over every place of their kind. They faded in on zooming from about 500 km down to 250 km | Farmland in Europe showed the fields of the Beauce in France, and forest north of 52° N showed Russian forest. | Alongside them went `regions.png` and `regions.txt`, saying which region each 1° square belonged to, and `sizes.txt`, saying how much ground each texture covered. Decision 16 explains how they were made and laid. | 39 MB |

**How sharp each pack was compared with its source.** A tile could be coarser than the data it
came from, about the same, or finer. When it was coarser, the tool averaged the source under each
point. When it was finer, the tool blended smoothly between the source's points, so the tile
looked smooth but didn't contain anything the source didn't. Nothing was ever made up. All the
distances below are north to south; east to west, the tiles and the sources both shrink away from
the equator, so the comparison held everywhere.

| Pack | Level | Source | Source spacing | Tile compared with source | What the tool did |
| --- | --- | --- | --- | --- | --- |
| Heights | 9 (153 m), in 2,619 squares | Copernicus | 92 m | 1.7 times coarser | Averaged the source points under each point |
| | 8 (305 m), in dune and rock squares | ETOPO | 463 m | **1.5 times finer** | **Blended between the source points.** It was kept because it was the first level that held everything ETOPO had; level 7 (611 m) would have blurred some of it away. |
| | 7 (611 m), everywhere else | ETOPO | 463 m | 1.3 times coarser | Blended between the source points |
| Land cover | 9 (153 m), in hills and mountains | WorldCover, the "160 m" download | 148 m | About the same | Took the most common kind of ground under each point |
| | 8 (305 m), everywhere else | WorldCover | 148 m | 2 times coarser | Took the most common kind of ground under each point |
| Water | 9 (153 m) | WorldCover | 148 m | About the same | Counted how much of the ground under each point was water |
| | 9 (153 m), north of 82.8° N and on the open sea | ETOPO, for land or sea | 463 m | **3 times finer** | **Blended between the source points**, though this only mattered along the far north coasts |
| Distant colour | 7 (611 m), on open ground | WorldCover's mix of kinds | 148 m | 4 times coarser | Averaged. This was deliberate: the variety inside each point came from the colour detail instead. |
| | 6 (1.2 km), everywhere else | WorldCover's mix of kinds | 148 m | 8 times coarser | Averaged |
| The colour of each kind of ground (`cover_colours.png`) | One value per quarter of a degree | Blue Marble "2 km" | 1.85 km | Much coarser | Averaged over about 30 km, on purpose, so the photo's shadows cancelled out (decision 12) |
| Colour detail | 8 (305 m), in the listed squares | Blue Marble "500 m" | 463 m | **1.5 times finer** | **Blended between the source pixels.** A point halfway between a pixel of 0.8 and one of 1.0 got 0.9. It was kept because level 7 would have blurred part of the picture away. |
| | 6 (1.2 km), everywhere else | Blue Marble "2 km" | 1.85 km | **1.5 times finer** | **Blended between the source pixels**, for the same reason |

## 1. The tile system

Every kind of terrain data was stored the same way, and that was what made it possible to put
detail only where it was needed.

- **Tiles and levels.** The world was cut into square tiles of latitude and longitude. Level 0 was
  just two tiles, the western and eastern halves of the world, and each level down cut every tile
  into four:

  | Level | Tile size | Distance between points (north to south) |
  | --- | --- | --- |
  | 3 | 22.5° | 9.8 km |
  | 5 | 5.6° | 2.4 km |
  | 6 | 2.8° | 1.2 km |
  | 7 | 1.4° | 611 m |
  | 8 | 0.7° | 305 m |
  | 9 | 0.35° | 153 m |

- **Only where it mattered.** A finer tile was stored only where it would visibly change the
  picture. Everywhere else, the game drew that area from the coarser tile above it.
- **Packs.** A pack was a folder of tiles named `<level>/<x>/<y>.<ext>`, plus a `pack.json` that
  recorded how it was baked. "The packs", near the top of this document, describes what each of
  the five held and what it was made from.
- **File formats** are described at the top of `src/Core/Terrain/HeightTile.cs` (heights) and
  `src/Core/Terrain/SurfaceTile.cs` (the other four). They were all compressed, and colour and
  detail were stored as JPEG pictures inside the tile.
- **Maps** of which level each pack stored where, and of the measurements that decided it, are in
  `docs/detail_maps` (see decision 1). Each pack's `decisions.csv` held those measurements, one row
  for every tile a bake looked at, whether it was kept or not.

### How the packs were combined

The game read all five packs (described in "The packs" near the top) for every point it drew.

**How a point was drawn:**

1. **Water** decided whether the point was land or sea, and where the coast was.
2. **Sea** was coloured using the sea shade from the distant colour pack.
3. **Land** took its colour from the distant colour pack from far away, and from the land cover
   pack up close. "Up close" meant wherever the land cover's points were at least about half a
   pixel apart on screen: below roughly 250 km of visible map where the land cover was finest (in
   mountains), and up to about 900 km where it was coarsest. In between, the two blended smoothly,
   and they agreed on average, so nothing jumped on zooming.
4. **Detail** then multiplied the land colour, near or far.
5. **Heights** shaded the result: slopes facing north-west got brighter, slopes facing away got
   darker. Up close, they also lifted the mountains.

**Distant colour and detail did different jobs.** Distant colour was the average colour of the
kinds of ground at a place, worked out from the land cover. If a point was 70% forest and 30%
grass, it got 70% of the forest colour and 30% of the grass colour. It never looked at the
satellite photo of that point at all. So inside a big area of one kind, like a desert that was all
"bare", every point got the same colour and the whole area turned into one smooth blur. Detail was
the correction: how much the satellite photo differed from that average, point by point. The game
multiplied the two together. Detail was never drawn on its own, and it was used both near and far,
on top of whichever land colour was being drawn.

![Distant colour and detail, switched on and off](packs/distant_colour_and_detail.png)

*Top: the Sahara from 2,500 km. Distant colour on its own was a smooth blur, and the detail added
the plateaus, sand seas and wind streaks. Bottom: the Alps from 80 km. Up close, the land cover
drew the ground (left), and the detail didn't change much there, because it faded out on steep
slopes where the photo's own shadows would have clashed with the slope shading. On the right is the
distant colour drawn up close instead, showing why the land cover took over near the ground.*

These pictures were taken with the screenshot test's `--no-detail` and `--no-cover` switches. Two
more went with them: `--no-relief` turned off the slope shading, and `--no-distant-colour` replaced
the land's distant colour with plain grey.

**How distant colour and detail were made**, following one spot in a desert as an example:

1. **A colour for each kind of ground, place by place.** Before anything else, the tool took the
   2 km NASA picture and, every quarter of a degree around the world, averaged the colour of all
   the pixels within about 30 km that WorldCover called each kind. Around the spot, all the "bare"
   pixels averaged out to a sandy tan. Averaging over that much ground cancelled out the photo's
   shadows. The result was `cover_colours.png`.
2. **Distant colour: the mix of kinds.** For every point of the finest tiles, the tool counted the
   WorldCover pixels under it by kind and mixed those kinds' colours in proportion, so 70% forest
   and 30% grass gave 70% forest colour and 30% grass colour. The spot was 100% bare, so it got the
   tan. The coarser tiles were averages of the finer ones, and levels 0 to 6 were stored (down to 7
   on open ground). The sea's shade came from its depth instead. Nothing from the satellite photo
   was copied in.
3. **Detail: the photo divided by the mix.** For each pixel of the satellite photo (2 km, or 500 m
   in the squares that used the sharper one), the tool worked out the same mix of colours for the
   ground under it, then divided the photo's real colour by that mix. The spot sat on a dark rock
   plateau about 60% as bright as the tan, so its detail was about 0.6 in red, green and blue. Over
   red sand nearby it might have been 1.1 for red, 0.95 for green and 0.85 for blue. The detail was
   eased towards 1 on steep slopes, where the photo's shadows were, and in the far north, and
   points that were mostly water were filled in from their neighbours.
4. **In the game: multiplying them back together.** Tan times 0.6 was the dark plateau again. From
   far away, distant colour times detail gave back the satellite photo's colours, minus its
   shadows on the slopes. Up close, the land cover's own colours took the place of the tan, and the
   same detail multiplied those.

**Why the detail didn't just do the distant colour's job.** Detail was only the difference from
the average, so on its own it was a grey map with faint marks on it. Forest and desert looked the
same, because each was close to its own kind's average.

![Detail on its own, on plain grey](packs/detail_without_distant_colour.png)

Storing the satellite photo's real colour instead of a difference would have let one pack do both
jobs from far away. But that was the design the game moved away from, for three reasons:

- **Up close, it couldn't sit on top of the land cover.** The close-up view drew each kind of
  ground with its own colour and clean edges. A difference could be multiplied onto any of those
  colours, but a real colour would have replaced them, bringing the blurry satellite photo back.
- **The photo had shadows in it.** The mountains in the photo were lit by the real sun, and those
  shadows clashed with the game's slope shading. The kinds' colours were averaged over about 30 km
  so their shadows cancelled out, and the detail faded out on steep slopes.
- **The photo had gaps.** Blue Marble was plain white north of 80° N, whereas the land cover covered
  the whole world, thanks to the Arctic fill.

Folding the detail into the distant colour wouldn't have saved anything either. The close-up view
still needed the detail as a multiplier, and it read the coarser detail tiles wherever there
weren't finer ones. Keeping them apart also helped modding: a kind's colour could be repainted in
`cover_colours.png` and the detail still applied on top.

`cover_colours.png` is in `tns-godot/data/base/cover/`, but the Godot editor doesn't show it. The
`data/` folder has a `.gdignore` file so that Godot doesn't try to import 2 GB of tiles, so it has
to be opened in Explorer or Finder instead.

## 2. Lists and caches made from the raw data

The sources themselves, what each one gave and how it was obtained, are listed in "The raw data
sources" near the top of this document. This section covers the smaller files made from them.

**Square lists**, in `tools/terrain/lists/`. These were small files, kept in git so a bake could be
repeated exactly:

| File | Made by | What it was for |
| --- | --- | --- |
| `rugged_squares.txt` | `terrain rugged` | The 2,000 steepest 1° squares, which got Copernicus heights |
| `relief_squares.txt` | `terrain bland` | 632 dune and rock squares with the most hidden relief, which also got Copernicus heights |
| `relief_squares_all.csv` | `terrain bland` | 1,538 squares with hidden relief. ETOPO went one level finer there, and their height detail was always kept |
| `detail_fine_squares.csv` | `terrain bland`, `terrain blandmap --list` | 2,083 squares where at least 2 of 9 patches looked bland and the 500 m Blue Marble helped |
| `open_squares.csv` | `make_open_squares.ps1` | 8,769 squares of open ground that wasn't mountains, where the colour went to level 7 and the detail to level 8 |
| `fill_squares.csv` | `make_fill_squares.ps1` | 2,496 squares: whole rainforests the bland survey had only reached in patches, and gaps in the lists |

The ground texture samples were chosen from two small files in `tools/terrain`. `sample_sites.csv`
had a typical place for each sample and how far around it to search, and `sample_windows.csv` had
the squares `terrain samplepick` chose, which `download_s2_windows.ps1` then downloaded.

**Generated files** used by the terrain tools:

| File | Made by | What it was for |
| --- | --- | --- |
| `terrain-derived/surface_colours.bin` and `.png` | `terrain surface` | The measured colour of each kind of ground |
| `terrain-bakes/detail_survey.csv` | `terrain plan` | Measurements for predicting how big a height bake would be |

## 3. Baking the heights

```
cd tns-godot/tools/terrain
dotnet TerrainTool/bin/Release/net10.0/terrain.dll bake recipes/base_earth.json --output ../../data/base/terrain-new
```

The recipe stacked three sources on top of each other. Where more than one had data, the later one
won:

| Source | Where | Finest level |
| --- | --- | --- |
| ETOPO | The whole world | 7 (611 m) |
| ETOPO again | Only in `relief_squares_all.csv` | 8 (305 m) |
| Copernicus | Its 2,619 squares | 9 (153 m) |

Here's what the tool did:

1. **Finest tiles first.** In each part of the world, it went down to the finest level any source
   had data for and read the heights there.
2. **Then the coarser tiles.** Each tile above was an average of the four below it. The edges of
   neighbouring tiles were averaged in the same way, so they always met exactly.
3. **Keep only what shows.** A tile was only saved if its slopes differed from what the coarser
   tile would draw by more than 6 m in 100 m (`detailSlope`) over more than 800 km² of ground
   (`detailAreaKm2`). There were two exceptions: levels 0 to 3 were always complete, and the
   squares in `relief_squares_all.csv` always kept their full detail (decision 7).
4. **Rounding.** Heights were rounded to 2 m, which compressed well. Anything below sea level was
   raised to 0, because the water pack drew the water.

**Joins between files.** ETOPO came in files of 15° and Copernicus in files of 1°, and a height
between the last pixel of one file and the first of the next needed both. Until 2026-12-02 each
file filled every height up to a pixel and a half past its own edge by repeating its edge pixels,
and the first file in the list won. So along every join, a strip up to about 800 m wide in ETOPO (about
180 m in Copernicus) took one file's edge pixel instead of a blend across the join: a ridge or
trench of a few metres that the slope shading, which steepened slopes three times, drew as a
straight line. It was too fine to see at the game's closest zoom (150 km of map from top to
bottom, about 140 m a pixel at 1920 by 1080), but `terrain preview` at 20 to 60 m a pixel showed
it on plain ground, and a closer zoom would have too: along 30° E west of the Nile delta, a ridge 5 m high
where the heights went 105.5, 110.8, 110.8, 110.8 and 99.2 m in steps of a few hundred metres, along 45° E in
Arabia, and as a cross at 8° E and 46° N in the Alps. It had been there since the first bake, and
was first blamed on a seam in Blue Marble. Turning the slope shading up and down in
`terrain preview` (`--relief 2` and `--relief 0`) showed it was in the heights, and its place, on
the join, showed why. Now each file first fills only the heights between its own pixel centres,
then the strip between two files is blended from both files' edge pixels (from all four where
four files meet), and only then does a file reach past its edge, for the edge of the data or a
lone file such as a drained valley (decision 21). Across the 30° E join the heights now went
110.8, 108.1, 105.5 and 102.4 m.

The same kind of line showed where Copernicus stopped, at the edge of its 2,619 squares: the
slope shading went from 90 m detail to ETOPO's 463 m in one step, a cross at 8° E and 46° N in the
Alps where one square of four had none. From 2026-12-02 Copernicus faded into ETOPO over the last
10 km inside its squares (`featherKm` in the recipe). The distance to the edge was worked out from
the squares themselves, not from what each tile held, so tiles either side of the edge agreed.

The result was `data/base/terrain`: 30,145 tiles, 1.18 GB, in about 18 minutes. Baking into a new
folder with `--output` and swapping it in when done kept the game working in the meantime.

Where did the time go? Measured on 2026-11-18 with timers in the baker, 84% of it went on
compressing the 30,145 tiles that were kept. Tiles were compressed with zlib at its slowest,
"smallest size" setting, which took about 175 ms a tile. Zlib's normal setting took 8.5 ms and made
the files 4% bigger (`terrain bench ../../data/base/terrain` compares the settings on real tiles).
Reading the sources for all 93,700 tiles the tool built while deciding what to keep was only 14%
of the time, and the open sea within that, which a check could have skipped, was 3.5%.

On 2026-12-02 the tool moved from .NET 8 to .NET 9, whose zlib is zlib-ng, a faster rewrite
that makes the same standard zlib files, so the game read them unchanged. On 150 real tiles it
compressed at the "smallest size" setting 2.7 times faster, with files the same size:

| Tiles | .NET 8 | .NET 9 | .NET 9 at the normal setting |
| --- | --- | --- | --- |
| Heights | 218 ms a tile, 5.29 MB | 82 ms a tile, 5.31 MB | 9 ms a tile, 5.36 MB |
| Land cover | 26 ms a tile, 0.70 MB | 9.5 ms a tile, 0.67 MB | 2.6 ms a tile, 0.73 MB |

The same day it moved on to .NET 10, the long-term support release, which compressed at the same
speed (45 against 44 ms a height tile on an idle machine) and ran a two-square era run in the same
6.9 seconds: the gain came from leaving .NET 8. The tool needed the .NET 10 SDK; the game itself
stayed on .NET 8.

`terrain plan` could predict in seconds how big the pack would be with different `detailSlope` and
`detailAreaKm2` values.

## 4. Baking the ground

```
dotnet TerrainTool/bin/Release/net10.0/terrain.dll surface recipes/base_surface.json
```

The heights were baked first, because in mountains the land cover went as deep as the heights did.

1. **Measuring the colour of each kind of ground** from Blue Marble, place by place, over about
   30 km (decision 12). The result was saved in `surface_colours.bin`, and `--recolour` measured it
   again.
2. **Making the finest tiles from the land cover.** For every point, the WorldCover pixels under it
   gave the most common kind of ground (for the cover pack), how much of it was water (for the
   water pack) and the blended colour of the land (for the surface pack).
   - Where WorldCover had nothing (the open sea, Antarctica, and everything north of about
     82.8° N), the heights decided what was land and what was sea. North of 82.8° N the kind of
     land came from `worldcover_arctic` (`landCoverFill` in the recipe), and in Antarctica it was
     snow.
   - The sea's shade came from its depth in ETOPO, and water more than 25 m above sea level was a
     lake.
3. **Building the coarser tiles and keeping only what showed**, separately for each pack:

   | Pack | Levels | Saved where |
   | --- | --- | --- |
   | cover | 7 and 8, plus 9 in hills and mountains (one level finer than the heights) | The kind of ground changed over more than 20 km² |
   | water | 0 to 9 | The coast would move over more than 1 km² |
   | surface | 0 to 6, plus 7 on open ground that wasn't mountains (`open_squares.csv`) | The colour changed noticeably over more than 100 km² |

4. **The colour detail** (decision 14). For every point, the real Blue Marble colour was divided by
   the colour its kinds of ground predicted and saved as a multiplier. It went down to level 6
   everywhere from the 2 km photo, and to level 8 from the 500 m photo in the squares listed in
   `detail_fine_squares.csv`, `open_squares.csv` and `fill_squares.csv`. It faded out on steep
   slopes, and north of 79.5° N, where Blue Marble was plain white (`pictureNorthLimit`).

The result, in `data/base`, was `cover` 415 MB, `water` 331 MB, `surface` 153 MB and `detail`
655 MB, and it took about 30 minutes: 21 for the first three and 9 for the detail. Measured on
2026-11-18, about half the time went on averaging, measuring, compressing and writing the coarser
tiles. The biggest part of that was compressing the land cover and water tiles at zlib's slowest
setting, which took 32 ms and 8 ms a tile, against 2 ms and 1 ms at the normal setting, for files
9% and 5% bigger. Building the 204,072 level 9 tiles from WorldCover, the heights and the colours
took 44%, and about 14% was the open sea within that, which a check could have skipped.

With the 1946 edits, the colour detail slowed from about 9 minutes to 47. Every tile within half
a degree of a changed place read a window of the picture about 135 pixels wider on each side,
so a changed place's detail could be averaged from the land round it the same way from both
tiles at a border. The towns and farmland touched three quarters of the land, so nearly every
tile read and worked out about four times as many pixels, mostly the same ones its neighbours
had just done. From 2026-12-01 each pixel was worked out once, in blocks of 64 by 64 that the
tiles near it shared (each thread kept its last 1,200 blocks), since a pixel's value depended
only on the pixel, not the tile. The detail then took 14.5 minutes, and all 36,260 tiles came out
byte for byte the same.

On 2026-12-02, on .NET 10, the whole ground bake took 29 minutes 14 seconds: 11.3 for the land
cover, colour and water and 17.5 for the detail. On .NET 8 the night before it had taken 36.6
minutes. The gain was all in the first part, which is mostly compressing, as the detail is mostly
worked out. From the same day a full bake (with `--clean`) built each pack in a fresh folder
beside it (`cover_next` and so on) and swapped them in only when everything was done. That
morning an update over the 20 correction boxes had been stopped a few minutes in, after it had
removed the old tiles in its boxes and before it wrote any new ones. At the coarse levels those
boxes reached most of the world, so it left the game with a third of its land cover, colour and
water tiles and no colour detail at all, which only a full bake could put right. An update still
works in place, so stopping one still leaves holes; it's a minute or two, so it's simply run
again.

Some useful options:
- `--detail-only` redoes just the colour detail.
- `--quick` compresses the tiles with zlib's normal effort instead of its smallest, much faster
  for files about 5% bigger (the same switch works for `terrain bake`): for trying things out and
  for updates, not for packs that get released.
- `--update west,south,east,north` rebakes one area of the real packs after its data has changed
  (about 2 minutes for a country-sized box) and leaves the rest of the map alone.
- `--region west,south,east,north` paints one area into empty folders, for trying out settings
  quickly. Never use it on the real packs.
- `terrain preview` draws an area from the packs as a picture, without starting the game.

## 5. Choosing where detail went: the bland survey

`terrain bland` scored every 1° square of land the way the game drew it at the closest zoom: how
much of it looked like a smooth, featureless wash. For the bland squares, it then checked what
better data would add, either hidden relief in the heights (dunes, rocky plateaus) or finer colour
from the 500 m Blue Marble. The square lists in section 2 came from it, and `terrain blandmap` drew
the result (`docs/bland_survey`). Running it again after a bake shows what's still bland.

## 6. How the game used the packs

The code is in `src/Map/Terrain/TerrainRenderer.cs` and `shaders/map/map_terrain.gdshader`.

- **Loading.** On starting, the game found the tiles in `data/base/<pack>`, then in
  `mods/<name>/<pack>` for each mod, in order of name. A mod's tile replaced the base tile in the
  same place.
- **Choosing tiles.** Every frame, it worked out which tiles the camera needed, and switched to a
  finer one wherever a tile would be more than 256 pixels wide on screen and a finer one existed.
  Tiles loaded from disk in the background, and until one arrived the coarser tile above was drawn
  in its place, so there were never any holes.
- **Sharp distant views on big screens.** The game laid its window out in a fixed 1600 by 900
  frame, and tiles were at first chosen in that frame too. On a 2560 by 1440 screen that stretched
  each point of a tile over up to 1.6 screen pixels, so fully zoomed out the map looked softer than
  the Blue Marble picture it came from. The distant views (tiles up to level 6) were then chosen
  by the screen's real pixels instead: fully zoomed out, level 3 instead of level 2, and at
  continent zoom about twice as many tiles. The close-up tiles, from level 7 on, kept the old
  choice, which kept the close-up views as fast as before and the land cover within the 2,048 tiles
  a graphics card allows in one texture
  (`sharp_distant_views/before_after.png`).
- **Loading speed.** The sharper distant views needed about twice as many tiles, and a new
  distant view at first took more than twice as long to fill in: 793 ms on average instead of
  343 ms, and 1.7 seconds for Europe seen from 6,000 km. Each kind of tile could only have 8
  loading at once, and only 6 tiles went to the graphics card each frame. After that, each kind
  could have 24 loading at once, up to 40 tiles of all kinds could be decoding together, and each
  frame sent as many tiles to the graphics card as fitted in 4 ms (at most 48). A new distant view
  then took 461 ms on average (Europe 952 ms), the slowest frame while loading was 31 ms, and
  panning was as smooth as before. With no overall cap it was about as fast but frames slowed to
  37 ms; caps of 24 and 12 gave smoother frames but slower loads (614 ms and 900 ms).
  `--load-distant` with the screenshot test measured this (see the README).
- **Deciding whether a tile was on screen.** For each tile, the game projected nine points (a 3 by
  3 grid) plus the point nearest the view target, and kept the tile if the box around them
  overlapped the screen with a 15% margin. Points beyond the horizon also counted towards that box.
  At first they didn't, and when the camera was tilted, a big tile reaching over the horizon could
  have all its near points off screen, so the whole tile was dropped and a strip of ground next to
  the horizon went missing. That showed as tiles popping in and out at the edge of the screen while
  tilting. `--tilt-sweep` with the screenshot test checked for this (see the README).
- **Fast loading.** A quality setting was added that loaded fewer tiles: coarser tiles towards the
  edges of the screen and the horizon, and no extra-sharp distant colour or colour detail (levels 7
  and 8), while the middle of the screen, the heights, land cover and coasts kept full detail.
  **O** toggled it in the game; the README has the measurements.
- **Graphics memory.** Each pack had a fixed number of slots on the graphics card, about 760 MB in
  all once the distant views were made sharp (about 400 MB before). When the slots were full, the
  tile used least recently made room.
- **What was seen at each zoom:**

  | Zoom (height of the visible map) | What was seen |
  | --- | --- |
  | Over 9,000 km | A flat map (in the Winkel tripel projection), drawn from the blended colour and the water |
  | 9,000 to 3,500 km | The map folded into a globe |
  | 3,500 to 2,200 km | The mountains rose to their true height |
  | About 800 to 250 km, at 2560 by 1440 | The land cover faded in over the blended colour, with each kind of ground drawn with clean edges and coloured from `cover_colours.png`. The fade was long on purpose (`cover_fade_km`), so the change was gradual. That included the land cover being a little darker, because small bright towns and roads were in the 160 m data the blended colour was mixed from, but often got lost from the 611 m land cover tiles |
  | About 500 to 250 km and closer | Ground textures cut from real satellite pictures faded in and added fine light and dark: field edges, gullies, the crowns of trees (decision 16) |
  | Always | The colour detail, slope shading lit from the north-west, the coasts from the water pack, and the sea shaded by its depth |

  Settings on the terrain material: `cover_sharpness` (how crisp the edges between kinds of ground
  were), `cover_fade_km` (where the land cover started and finished fading in, in km per pixel),
  `ground_texture_strength`, the sea colours `sea_shallow`, `sea_shelf`, `sea_deep` and
  `lake_colour`, and `procedural_strength` (made-up fine detail, which was left off; see
  decision 16).
- **Rivers near the sea.** Rivers and lakes were baked with the sea's tone for no depth, the bright
  shallow-sea colour, when below 25 m (`lakeAboveM`), and the dark lake colour above it, so a river
  climbing past 25 m changed colour in one step, as along the lower Volga, the lower Dnieper and
  the Amazon. From 2026-12-01 the shader faded water baked with no depth from the sea's colour at
  sea level to the lake colour at `inland_water_m` (25 m), so a river darkened gradually as it
  climbed. Real sea had a depth and kept its own colour.

## 7. Rebuilding everything from scratch

To just run the game on a new computer, there's no need to rebuild anything: the baked packs are
attached to a GitHub release, so download the zips from it and unzip them into `data/base` (see
"Running" in the README). After a rebake, `make_pack_release.ps1` publishes the new packs the
same way ("Sharing the baked packs" in `tools/terrain/README.md`).

To rebuild the packs themselves on a new computer, from `tns-godot/tools/terrain`, with .NET 8 and
GDAL installed (these steps are for Windows):

1. `download_etopo2022.ps1` (about 5 GB)
2. `download_worldcover.ps1` (about 1 GB)
3. `download_bluemarble500.ps1` (351 MB, which becomes 1.9 GB once converted)
4. Put the 2 km Blue Marble in `terrain-sources/bluemarble_2km` (from the Unity project or from
   NASA), or point `colourImage` in `base_surface.json` somewhere else.
5. `download_copernicus90.ps1 -List lists\rugged_squares.txt`, then again with
   `-List lists\relief_squares.txt` (about 10 GB in all). New lists come from `terrain rugged`, run
   on a bake made with ETOPO only, and from `terrain bland`.
6. Unzip the Natural Earth glacier outlines into `terrain-sources/natural_earth`, then run
   `make_arctic_cover.ps1`, which takes a few seconds.
7. `dotnet build -c Release TerrainTool`
8. `terrain bake recipes/base_earth.json` (about 18 minutes)
9. `terrain surface recipes/base_surface.json` (about 30 minutes)
10. Check the result: run the game's screenshot test and `--surface-tour`, and redraw both maps for
    each pack into `docs/detail_maps` with `terrain map` and `terrain decisions`.

The ground textures have their own steps, described under "Close-up ground textures" in
`tools/terrain/README.md`.

## 8. Modding

A mod is a folder in `mods/` containing any of the same pack folders (`terrain`, `cover`, `water`,
`colour`, or the older `surface` and `detail`). Its tiles replace the base ones, and it only needs
the tiles it changes. Where a mod stops, the packs beneath it stop too: a mod tile with none of the
mod's own finer tiles below it hides every finer tile of the base beneath, so zooming in never
brings the replaced ground back. A mod that changes a place therefore replaces it down to its own
deepest level there, and a region bake does exactly that.

- **Heights** are easy. Use `terrain export` to save an area as a GeoTIFF height image, edit it in
  any image editor, then bake it over the base pack with `onlyBounds` (see `tools/terrain/README.md`).
  No raw data is needed for this.
- **The kind of ground** (forest to desert, a new lake, new farmland) is one file to paint.
  `terrain coveredit <surface recipe> W S E N` copies the land cover files round the area into the
  recipe's `landCoverEdits` folder; paint them with WorldCover's values (the command lists them),
  then bake the area again with `terrain surface <recipe> --update W,S,E,N` and join the colour
  pack. The bake compares the painted copies with the originals: water and the distant colour
  follow the new kinds, and where the ground changed, the pattern is taken from nearby ground of
  the new kind. Where there is none of that kind nearby (farmland painted into open desert), the
  new ground is plain, with only its close-up ground texture.
- **The colour of each kind of ground** is one picture, `cover_colours.png` (one world map per
  kind, half a degree a pixel). Repaint a copy and name it in the surface recipe's
  `coverColourEdits`: the distant colour is baked from it and the game draws the close view from
  it, while the pattern stays measured against the colours as they were, so the new colour shows
  at every zoom with the ground's own light and dark. `classColours` in the recipe sets one colour
  for a kind everywhere.
- **A ground texture** can be replaced with the mod's own `ground/<kind>.png` next to its `cover`
  folder, plus a line in `sizes.txt` saying how much ground it covers (for example `crop 88`).

## 9. Shipping

The game only needs `data/base/{terrain, cover, water, surface, detail}`, about 2.7 GB, plus the
39 MB of `data/base/ground`. Godot doesn't export `data/` (it has a `.gdignore` file), so a release
has to copy it next to the game's executable, along with an empty `mods/` folder. Leave out any
backup packs (`-prev`, `-old`, `-before-...`), the `decisions.csv` file in each pack (11 MB of
records for people, which the game never reads), and everything in `tools/`, `docs/` and
`terrain-sources/`.

## Design decisions

These were the choices that shaped the terrain, along with why each one was made and, where it
helps, pictures of the difference. They're grouped by the pack they affected (see "The packs"
above). The first group applied to all of them.

### For all packs

#### 1. Detail only where it could be seen

Storing the whole world at the finest detail would have taken tens of gigabytes, and most of it
would have been wasted. Large parts of the world, like the sea, the great plains and the ice
sheets, look the same however far in one zooms. So the terrain was split into tiles at many levels
of detail, and a finer tile was only stored where it would actually change what was seen.
Everywhere else, the game just stretched the coarser tile above it. Mountains, coasts and dune seas
got fine tiles; the middle of the ocean stayed coarse.

To decide whether a tile "changed what was seen", the tool compared slopes, because slopes were
what the slope shading showed. A finer height tile was kept only if its slopes differed from the
coarser tile's by more than 6 m in every 100 m, over more than 800 km² of ground. That one rule
shrank the height pack from 1.7 GB to 714 MB without any visible loss.

![Which level of height detail is stored where](detail_maps/heights.png)

*How much height detail was stored around the world. The mountains went down to the finest level,
a point every 153 m, while the oceans and plains stayed coarse. The other maps in
`docs/detail_maps` show the same thing for the other packs.*

Every bake also wrote down the measurement behind each of these choices, whether the tile was kept
or not, and a second map for each pack showed it. There was one world map per level, with each tile
coloured by how much it would change the picture compared with the limit. Blue tiles were under the
limit and left out. (Striped blue ones were kept anyway, for some other reason, such as a finer
tile below them being kept.) Yellow to red tiles were over the limit and kept. Light blue and
yellow were the borderline cases that a small change in the setting would flip.

![How much each height tile changed the picture, level by level](detail_maps/heights_decisions.png)

*The measurements behind the height map above. At level 9 (bottom right), only the yellow tiles,
1 to 3 times over the limit, were kept; they're the orange level 9 areas in the first map. Every
pack got the same pair of maps (`docs/detail_maps/*_decisions.png`). For the exact formulas, "What
each pack measures" in `tools/terrain/README.md` gives each measurement as an equation, along with
its limit and why that limit was chosen.*

| Pack | When a finer tile was kept | Map of the result | Map of the measurements |
| --- | --- | --- | --- |
| Heights | The slopes changed by more than 6 m in 100 m over more than 800 km² | `heights.png` | `heights_decisions.png` |
| Land cover | The kind of ground shown changed over more than 20 km² (level 7 was kept wherever there was land) | `land_cover.png` | `land_cover_decisions.png` |
| Distant colour | The colour changed noticeably (by more than 0.04) over more than 100 km² | `distant_colour.png` | `distant_colour_decisions.png` |
| Water | The coast moved over more than 1 km² | `water.png` | `water_decisions.png` |
| Detail | The detail changed by more than 0.05 over more than 100 km² | `detail.png` | `detail_decisions.png` |

#### 2. Easy to mod

Every pack was made just a folder of tiles, so that a mod could simply be another folder of tiles
replacing the base ones in the same places. A mod only needed to include the tiles it changed. The
heights could even be exported as an image, edited in any image editor and baked back in.
"Modding" above has the details.

#### 3. Ship the result, not the raw data

The raw data added up to about 18 GB, but the game only ever read the baked packs, which were
2.7 GB. So the raw data stayed in `terrain-sources/`, outside the game project and outside git.
Godot never saw it, and it never shipped.

#### 4. Fixing one area without rebaking the world

Baking the ground for the whole world took about half an hour. When only one area needed to
change, say to fix bad data or repaint a region, `terrain surface ... --update west,south,east,north`
rebaked just that area in a minute or two and left the rest of the map exactly as it was. The
heights later got the same.

From 2026-12-02 the tools also found the areas themselves (`--changed`, or
`tools/terrain/bake_changed.ps1` for all three steps). Each bake wrote down every input file it
read, with a fingerprint of its contents and the box of ground it covered, and the next run
compared. The 1946 edits compared the recipe item by item with the one the last run used, so a
changed lake or hand correction redid only its squares. Adding a correction for the North China
Plain then took under 2 minutes from the recipe to the packs, against about 28 for a whole era
run and a full ground bake. Whole-world runs were kept for changes that applied everywhere, and
as a last pass before a release, since a region run came out slightly differently near its edge.

Making the bakes themselves faster the same day took the whole era run from 13 to 10 minutes and
the colour detail from 16 to under 7, mostly by blending each place once instead of once for every
tile that reached it, and by letting each thread keep the blocks it had just read rather than
queue for a shared cache. `tools/terrain/README.md` ("How the bakes were made faster") has the
details.

### For the heights (`terrain`)

#### 5. Mountains at their true height

Mountains were drawn at their real height and never stretched taller. Exaggerating them would have
made the world look dramatic, but wrong, and the map would no longer have matched real heights.
To keep the mountains easy to read anyway, the slope shading pretended slopes were three times
steeper than they really were. That only changed how light or dark the slopes looked; the ground
itself stayed at its true height.

#### 6. Fine heights only for the most interesting ground

The whole world's heights came from NOAA's ETOPO 2022, which had a point every 463 m, included the
sea floor and was a 4.9 GB download. On top of that, the 2,000 most rugged 1° squares (the
mountain ranges) and the dune seas also got Copernicus heights, which were five times sharper,
with a point every 92 m. Getting Copernicus for all the world's land would have been about ten
times the download. These 2,619 squares came to 9.8 GB, and they were exactly the places people
love to zoom in on.

#### 7. Real dunes instead of smooth sand

The rule from decision 1 decided that gentle dunes were too slight to be worth keeping. But
because the slope shading made slopes three times steeper, those dunes would actually have shown.
The fix was a list of dune seas, rocky plateaus and steppe, found by the bland survey
(decision 15), that were always kept at full detail no matter what the rule said.

| Before: smooth sand | After: real dunes from the height data |
| --- | --- |
| ![Erg Chech before](desert_test/erg_chech_base.png) | ![Erg Chech after](desert_test/erg_chech_both.png) |

*Erg Chech in the Sahara, up close. On the left the dunes had been thrown away; on the right
they were kept, and the slope shading picked out every ridge.*

### For the land cover (`cover`)

#### 8. Drawing the ground from what was there, not from a photo

The first version simply laid a NASA satellite photo (Blue Marble) over the globe. Up close it
went blurry, and the sunlight and shadows baked into the photo clashed with the game's own
lighting. So the ground came to be drawn from **land cover**: a map of what kind of ground every
place was (forest, grass, farmland, town, bare rock, snow, water, wetland, mangrove, moss), from
ESA's WorldCover 2021. Each kind of ground got its own colour and clean edges, so coasts, lakes and
rivers stayed crisp at any zoom. And nothing repeated or swapped around on zooming, which had been
a problem with the old Unity version's tiled artwork.

![The Venice lagoon in the game: crisp coast, lagoon and rivers](land_cover/surface_ingame_venice.png)

*The Venice lagoon. The coast, the lagoon and the rivers all came from the land cover, so they
stayed sharp up close.*

#### 9. A smaller land cover download

WorldCover at its full sharpness, a point every 10 m, was an 11 GB download, which was just too
much. A version shrunk to a point every 160 m was only about 1 GB, and that was still finer than
the game ever drew. In hills and mountains the land cover went one level finer than the heights (a
point every 153 m in the Alps), because the patches of forest, meadow, rock and snow on a
mountainside were smaller than the slopes they sat on.

#### 10. Sharp edges that weren't pixelated

The first close-up drawing coloured each point by whichever kind of ground was most common there.
In the Alps that looked like a mess of blocky pixels. So the game was changed to blend the kinds of
ground around each point smoothly and then sharpen the result, leaving edges that were clean but
followed the land in curves.

| Before: blocky | After: smooth but sharp |
| --- | --- |
| ![Alps before](land_cover/alps_before_2x.png) | ![Alps after](land_cover/alps_after_2x.png) |

*The Alps up close. On the left, the edges of forest, rock and snow were stair-stepped; on the
right they followed the land smoothly.*

#### 11. Filling in the far north

Two of the sources had nothing near the North Pole. WorldCover came from the Sentinel-2
satellites, which never looked further north than about 82.8° N, and Blue Marble turned plain
white north of 80° N. So the north coasts of Greenland and Ellesmere Island came out as
water-coloured land covered in streaks. The fix: the heights decided what was land and what was
sea up there, the ice came from Natural Earth's glacier outlines (a 1.6 MB download), everything
else became bare ground, and the colour detail faded out north of 79.5° N. The ice outlines were
rougher than WorldCover's, but hardly anyone zooms in that far north.

| Before | After |
| --- | --- |
| ![North Greenland before](greenland_fix/peary_land_before.png) | ![North Greenland after](greenland_fix/peary_land_after.png) |

### For the water (`water`)

The water pack didn't have any decisions of its own; it came out of the land cover work. Its
coasts, lakes and rivers came from WorldCover's water and were drawn where the share of water
crossed the halfway mark, which kept them as crisp as the land cover's edges (decisions 8 and 10).
In the far north, where WorldCover had nothing, the heights decided what was land and what was sea
(decision 11).

### For the distant colour (`surface`)

#### 12. Colours measured from real photos, without their shadows

Every kind of ground needed a colour, and "bare ground" in the Sahara isn't the same colour as in
Arabia. So the tool measured the average Blue Marble colour of each kind of ground, place by place,
over about 30 km. Averaging over that much ground cancelled out the photo's shadows, since slopes
face every which way, so the game's lighting was the only lighting seen, while the regional colour
survived. These colours were stored in `cover/cover_colours.png`, which also made it the easiest
place to repaint them. The distant colour was made by mixing them, and the land cover was painted
with them up close, so any change made there showed at every zoom.

#### 13. Sharper world and country views

Most of the game is played zoomed out to about the size of a country, so the distant views
mattered most. The distant colour and detail tiles were made twice as sharp: they came to use the
full 257 by 257 points, and the game switched to a finer tile as soon as one would be more than 256
pixels wide on screen.

| Before | After |
| --- | --- |
| ![Iran before](final_views/00_country_iran_before.png) | ![Iran after](final_views/03_country_iran.png) |

*Iran at country zoom. The mountain ranges, salt flats and river valleys were crisper on the
right.*

### For the colour detail (`detail`)

#### 14. Bringing back the variety in deserts

With one colour per kind of ground, a whole desert was a single kind ("bare"), so from a distance
it turned into a smooth blur: the Sahara lost its dark rock plateaus and red sand seas. The fix
was the **detail pack**. For every place, it stored how much the real photo's colour differed from
the colour that place's kind of ground predicted, and the game multiplied that difference back in.
It faded away on steep slopes, where the photo's own shadows would otherwise have shown.

| Before: one smooth blur | After: plateaus, sand seas and wind streaks |
| --- | --- |
| ![Sahara before](colour_detail/sahara_before.png) | ![Sahara after](colour_detail/sahara_after.png) |

| Before | After |
| --- | --- |
| ![Southern Africa before](colour_detail/southern_africa_before.png) | ![Southern Africa after](colour_detail/southern_africa_after.png) |

#### 15. Sharper photos only where they helped

Blue Marble also came in a sharper version, with a point every 500 m instead of every 2 km
(1.9 GB). To work out where it was worth using, the **bland survey** (`terrain bland`) looked at
every 1° square of land, scored how flat and featureless it looked up close, and tested whether
sharper photos or sharper heights would fix it. The sharper photos only went into the squares
where they helped, 2,083 of them once the survey scored nine patches per square instead of one.
The Kalahari and the forests of the Guianas were good examples. In mountains they added almost
nothing (tested in the Pyrenees), because the heights already carried the detail there.

The survey looked at the closest zoom, and up there the land cover already made farmland look busy
enough. At country zoom, though, with 300 to 500 km of map on screen, the distant colour was what
showed, and on open flat ground it looked like soft blobs. So the sharper photos, plus one extra
level of distant colour, also went into the 8,769 squares of open ground that wasn't mountains
(`open_squares.csv`): deserts, fields, grassland, shrub, tundra and wetland. Forest, ice and
mountains were left out, because there the slope shading and land cover already carried the look
(tested on 2026-11-18, `limit_test/open_ground_rule.png`).

![Where each list puts the sharper detail: blue the bland survey, orange open flat ground, green both, purple gaps filled](bland_survey/square_lists_map.png)

The bland survey reached the great rainforests (the Amazon, the Congo, Borneo, New Guinea and the
Guianas) and patches of Siberian forest, where up close everything was the same dark green. The
open-ground list reached the deserts (the Sahara, Arabia, Australia, the Gobi and Iran), the farm
belts (the Great Plains, the Po valley, Ukraine and southern Russia, India's plains and the Nile)
and the Arctic tundra. Both lists covered the Kazakh steppe, the northern Great Plains, the Pampas
and the Kalahari.

The purple squares came from a third list, `fill_squares.csv`, made by `make_fill_squares.ps1`. It
filled in whole rainforests that the bland survey had only reached in patches (the Amazon, the
Congo, West Africa, Borneo, New Guinea and north Queensland), plus any square with at least 5 of
its 8 neighbours on a list. Without it, the detail switched from sharp to blurry along the edge of
a square, which showed as a straight line running through the Congo forest
(`limit_test/congo_fill.png`). After any change to the lists, `tools/terrain/draw_square_lists.ps1`
redraws this map.

![Bland survey map: where the ground looks featureless up close](bland_survey/bland_map.png)

*The bland survey. There are more pictures, and the fixes it led to, in `docs/bland_survey`.*

### For the ground textures (`data/base/ground`, not really a pack)

#### 16. Close-up ground: textures cut from real satellite pictures

**The problem.** At the closest zoom, one pixel on screen covered about 100 m of ground, but the
sharpest colour the map stored only had a point every 300 m. So up close the ground looked soft,
like a photo that had been blown up too far.

**Made-up detail was tried first, and didn't work.** The game could invent fine detail by itself
(procedural noise), which cost nothing to store. It was tried in the Sahara, the Kalahari and the
Alps. It looked fake, like a pattern stamped over the ground that didn't follow the real land, and
it cost 2 to 9 ms every frame. It was left in the shader, but switched off (`procedural_strength` 0).

| Plain | Made-up ridges |
| --- | --- |
| ![Sahara plain](procedural/sahara_1_off.png) | ![Sahara with made-up ridges](procedural/sahara_3_ridges.png) |

*The made-up ridges on the right looked like a pattern laid on top of the ground, not like the
ground itself.*

**What was used instead: a texture of real ground for each kind.** Each kind of ground (farmland,
grassland, forest and so on) got a texture cut from a real satellite picture of a typical place of
that kind. The picture was the Sentinel-2 one that ESA's WorldCover was made from, at 10 m a
pixel, and free to use (CC BY 4.0).

The texture only kept the *fine* light and dark from that picture, anything smaller than about
500 m, and threw away everything coarser. For example, if one field in the Iowa sample was 15%
brighter than the ground around it, the texture brightened that spot by 15%. But if a whole county
was a little greener than the next, that wasn't in the texture at all. On average the texture was
exactly 1, meaning no change, so it never shifted the colour of the map. From further out, the map
looked the same with or without it; up close, it added sharp field edges, gullies and the crowns of
trees.

It wasn't accurate, and it wasn't meant to be. Iowa's field pattern turned up on Ukrainian farmland
too, so it wasn't the real pattern of the place being looked at. The goal was ground that looked
sharp and believable, not a map of every field.

![Close-ups without and with ground textures](ground_textures/ground_textures.png)

**How a texture was laid on the map.** One texture covered 88 km of ground, so at the closest
zoom, with about 270 by 150 km on screen, it would show up about five times. Laid down like floor
tiles, those copies would have lined up in a grid the eye would spot straight away. So instead the
map was cut into hexagons, each about a quarter of a texture across (22 km), and each hexagon
showed a different piece of the texture:
- moved to a random spot in the texture,
- turned by up to 10° (no more, because fields and dunes run in a direction that a full turn
  would scramble),
- flipped east to west, north to south, both or neither (which kept fields lined up with the
  compass),
- and shown anywhere from 0.75 to 1.33 times its size.

Where two hexagons met, their patterns were blended in a way that kept the contrast. A plain
average would have washed the pattern out into a blur along every edge.

The textures faded in on zooming: they started at about 500 km of visible map and were fully on by
about 250 km. Any further out they would have been too fine to see and would only have slowed
things down.

**The samples had to be plain and typical.** The same texture was laid over every place of its
kind, so anything unusual in its sample showed up again and again. A single lake in the Kazakh
sample would have put that same lake on every steppe in the world, about five times on one screen.
The first samples had exactly this problem: the Kazakh one had white salt pans, a road and some
lake shores, and they showed up as the same white marks stamped every 10 km.

So each sample came to be chosen in two steps:

1. **A search** (`terrain samplepick`). For each kind of ground, it looked at the land cover map
   within a few degrees of a typical place and scored every 88 km square there. It asked how much
   of the square was that kind of ground, whether every part of it was (a square that was all
   farmland on one side and all forest on the other scored badly), how little water there was, and
   how few towns and lakes (any 2 km patch that was mostly buildings or mostly water). The best
   square won. For example, the Kazakh steppe square it chose was 99.8% grassland, with no water,
   towns or lakes. Ground that looked the same from above counted as belonging, like pasture
   between fields or grass between bushes.
2. **A look by eye.** Every square it picked was then looked at. The land cover map was too coarse
   to catch everything, and six of the squares still had something in them that would repeat, so
   those were moved by hand:

| Sample | What the search's square had in it | Moved to |
| --- | --- | --- |
| Latin American farmland | Dark strips of forest along every stream (Mato Grosso) | Paraná, Brazil |
| European farmland | Large woods west of Chartres | The open Beauce, France |
| Middle Eastern farmland | Irrigation circles, desert and a river (Harran, Turkey) | The Nineveh plain, Iraq |
| South Asian farmland | Semi-desert and a canal (Rajasthan) | Haryana, India |
| North American bushland | Canyons and pale badlands (Owyhee, Oregon) | The Oregon high desert |
| North American forest | White scars from mountaintop coal mining (West Virginia) | The forests of Pennsylvania |

The farmland samples kept their small villages. Every 88 km of farmland has some, and they're part
of what farmland looks like from above. The North China one had the most, just like the real plain.

**Standout spots were toned down.** Even plain ground has a few spots that are much lighter or
darker than the rest, like a white salt pan out on the steppe, and those were exactly what the eye
caught when they repeated. So the texture maker eased back any light or dark much stronger than
the sample's usual variation. In the Kazakh sample, for instance, ordinary ground varied by about
±8%. A salt pan 80% brighter than its surroundings was cut down to about 20% brighter, while the
ordinary ±8% was left almost untouched (`terrain groundtex --soften`, which softened anything beyond
2.5 times the usual variation; 0 turned it off).

![Before and after softening and mirroring](ground_textures/repeats_before_after.png)

*The Kazakh steppe before (left) and after (right) softening: the repeated white marks were gone.*

**Why 88 km samples.** The first samples covered 44 km, so each one showed up about 20 times on a
single screen; at 88 km it was about five. The texture stayed at 1024 by 1024 pixels, so each pixel
came to cover 86 m instead of 43 m. That cost no sharpness, because at the closest zoom a screen
pixel was about 100 m anyway, and it used exactly the same graphics memory.

![The first textures, softened and mirrored, and the bigger samples](ground_textures/bigger_samples.png)

*From left to right: the first textures, the softened and mirrored ones, and the bigger, plainer
samples.*

**Which samples were used.** These were the standard textures, used everywhere unless a regional
one took over:

| Kind | Sample place |
| --- | --- |
| Farmland | Iowa, 41.6° N 95.2° W |
| Grassland | Kazakh steppe, 47.7° N 71.8° E |
| Bushland | Australian outback, 28.05° S 133.4° E |
| Forest | Congo rainforest, 0.5° N 22.5° E |
| Wetland | Pantanal, Brazil, 18.5° S 56.5° W (44 km; see below) |
| Bare ground | None, because the heights already showed the dunes (see below) |

Tundra, ice, towns, mangroves and water didn't get a texture.

**Regional versions.** One place per kind didn't fit the whole world. Iowa's grid of roads, a mile
apart, looked wrong on Indian or French farmland, for example. So some kinds got a version for
each region. A small map, `data/base/ground/regions.png`, had one pixel per 1° square, saying which
region the square was in (roughly a continent) and, in a few places, a zone that crossed regions
(the northern forest belt). A zone's version won over a region's, and a region's won over the
standard one. So farmland in Finland was in the Europe region and got the Beauce texture, but
forest in Finland was also in the boreal zone, so it got the Russian forest texture instead of the
Congo one.

| Kind | Region or zone | Sample place |
| --- | --- | --- |
| Farmland | Europe | The Beauce, France, 48.25° N 1.65° E |
| Farmland | Northern Eurasia | Southern Russia, 48.75° N 41.7° E |
| Farmland | South Asia | Haryana, India, 29.6° N 75.55° E |
| Farmland | East Asia | North China plain, 32.8° N 114.8° E |
| Farmland | Southeast Asia | Thai rice paddies, 13.55° N 102.8° E |
| Farmland | Latin America | Paraná, Brazil, 22.75° S 54.15° W |
| Farmland | Sub-Saharan Africa | Northern Nigeria, 14.0° N 7.25° E |
| Farmland | Middle East and North Africa | Nineveh plain, Iraq, 35.95° N 42.55° E |
| Farmland | Australia | New South Wales, 34.4° S 147.2° E |
| Forest | Boreal zone (north of 52° N) | Russian forest, 59.65° N 47.5° E |
| Forest | North America | Pennsylvania, 41.65° N 78.35° W |
| Grassland | Africa and Latin America | Serengeti savanna, 2.55° S 35.05° E |
| Bushland | North America | Oregon high desert, 43.25° N 119.95° W |

Where two regions met, there was no straight line. Each hexagon picked its version from a point
up to half a degree away from its centre, so hexagons of both versions mixed together over about
100 km, and hexagons with different versions blended across their whole width.

The two were compared at the closest zoom, away from the sample places
(`ground_textures/standard_vs_regional_1.png` and `_2.png`). India's farmland lost the American
grid and got fields dotted with villages instead. Germany, Russia, Thailand, West Africa and
Australia got irregular fields instead of the grid. And the northern forest got a much richer
pattern than the Congo canopy. The regional versions could be turned off to compare, with
`RegionalGroundTextures` on the Terrain node or `-- --ground-standard`, a switch meant to go once
the choice was settled.

Every texture next to the sample it came from is in `ground_textures/textures_and_sources.png`, and
the regions in colour in `ground_textures/regions_map.png`. Both were drawn by
`tools/terrain/draw_ground_textures.ps1`.

**Wetland kept a 44 km sample.** Wetlands are patchy everywhere. No 88 km square on Earth was more
than about 60% wetland, so a bigger sample would have been half something else. Each kind's size
was written in `data/base/ground/sizes.txt` (for example `crop 88` and `wetland 44`), and the game
sized each kind's hexagons to match. A kind's regional versions had to be the same size as its
standard one.

**Deserts didn't get a ground texture.** Compared side by side, the slope shading from the heights
already showed the dunes (the sand seas had 90 m heights), and a texture added very little
(`ground_textures/deserts_heights_only.png`). Only rock plateaus like the Tassili lost a bit of
fine rock pattern. The work on desert textures was kept, but switched off (see below).

**What it cost.** Measured at 2560 by 1440 (`--pan-test` and `--memory-report`):

| | Without ground textures | With them |
| --- | --- | --- |
| Time per frame, closest zoom over Europe | 11.6 ms | 15.6 ms |
| Time per frame, country view (600 km) | 7.5 ms | 7.5 ms |
| Graphics memory | | About 25 MB more (787 MB in all at the time) |
| Files in `data/base/ground` | | 19 PNGs, 39 MB |

The textures were compressed on the graphics card (BC7), with no visible difference. Compressing
took about 0.4 s per texture, so the game only did it once and kept the result in its user folder
(`user://ground_cache`), redoing it when a texture file changed. The extra 4 ms was spread across
all the hexagon work: reading the textures, the random numbers, the region lookups and the maths.
Faster sine and cosine and fewer blur levels were tried, and neither saved anything measurable.

**Switches for testing.** In the game, **P** turned the ground textures on and off, with the debug
readout showing which. The screenshot test took `--no-ground-textures`, `--ground-strength=N`,
`--ground-plain` (laid like floor tiles, without hexagons), `--ground-standard` and
`--ground-uncompressed`. On the map material there was `ground_texture_strength`, and
`ground_texture_far_km`, which set the zoom where they started, in km per pixel.

**Things that went wrong along the way:**
- The first try drew everything sheared, leaning about 47° in Iowa. East was being measured from
  0° longitude, and that leaned more the further away it got. The fix laid each hexagon's piece
  flat around its own centre and started the hexagon grid over every 30° of longitude. The pattern
  changed along those 12 lines, but not noticeably.
- The first Middle East sample, from the Nile delta, put a thin fake river across Iraq's farmland.
  The delta's branches are 30 to 40 km apart, so any square there had one in it.
- Mirroring on its own didn't stop the repeats. Toning down the standout spots did.

**Kinds of desert (switched off).** The land cover map had just one class, bare ground, for sand
seas, rock plateaus, gravel plains and salt flats, so a single desert texture put rock blotches on
smooth sand. Before deserts lost their texture, each bare 1° square was matched to the desert
sample it looked most like, judged by how much fine texture, brightness, redness and relief its
500 m picture had (`make_ground_regions.ps1`). That way star dunes got the star dune texture,
gravel plains got the gravel one, and so on. Running `make_ground_textures.ps1 -Pick "...,bare=bare_rock"`
brings it all back:

| Desert sample | Place | Squares |
| --- | --- | --- |
| Gravel with rocky hills | Gobi, 42.5° N 104.5° E | 514 |
| Rock plateau | Tassili, 25.5° N 9.5° E | 484 |
| Linear dunes with outcrops | Erg Chech, 24.5° N 2.5° W | 306 |
| Smooth sand sheet | Selima, 21.5° N 29.5° E | 269 |
| Rows of dunes | Taklamakan, 38.5° N 83.5° E | 134 |
| Gravel plain | Tanezrouft, 23.5° N 0.5° E | 102 |
| Great crescent dunes | Rub al Khali south of Liwa, 22.5° N 54.5° E | 96 |
| Star dunes | Grand Erg Oriental, 30.5° N 7.5° E | 74 |
| Red dunes with a few outcrops | Namib, 25.25° S 15.25° E | 63 |
| Long dune ridges | Great Sand Sea, Egypt, 26.5° N 25.5° E | 43 |

Salt flats couldn't be told apart from bright gravel this way, so Iran's salt flats would have got
the Gobi texture; fixing that would have needed a map of salt flats. The Rub al Khali texture kept
light and dark up to 2 km instead of 500 m (`--blur-for bare_sand_sea=2000`), because its dunes are
1 to 3 km apart. These desert samples were all 44 km, so if deserts ever get textures again,
they'll need the same 88 km treatment as the others.

### For the year 1946 (`terrain era`)

The game starts in 1946, but every source above was modern. WorldCover saw the ground in 2021,
Blue Marble in 2004, and ETOPO was from 2022. In the 75 years in between, reservoirs drowned
whole valleys, the Aral Sea and Lake Chad shrank to a fraction of their size, towns grew many
times over, and forest from the Amazon to Thailand was cleared for fields. Left as it was, the map
would have shown all of that. Decisions 17 to 26 were how the map was turned back to 1946, and
decision 27 lists what was still modern. After them, "Why a place looks different from the raw
sources" is a guide for tracing any one place back to the step that changed it.

#### 17. One edited copy of the land cover, not edited packs

All the 1946 changes were made to the land cover, before baking, by
`terrain era recipes/era_1946.json`. It wrote an edited copy of each WorldCover file it changed
into `terrain-derived/worldcover_1946`, and the ground bake read that copy in place of the
original (`landCoverEdits` in `base_surface.json`). Everything else followed from the land cover:
the kind of ground, the water, the distant colour and the colour detail. Two more outputs went
alongside it:
- **The water level of each refilled lake** (`lake_levels_1946`), which the water pack used for
  the lake's colour.
- **The ground height of each drained valley** (`valley_heights_1946`), which `base_earth.json`
  laid on top of the other height sources (decision 21).

Editing the source rather than the packs meant every change could be redone from the recipe,
checked as a land cover map before an hour of baking (`terrain covermap`), and compared with the
untouched original. The edits always ran in the same order, each working on the result of the
one before:
1. Lakes were refilled (decision 18).
2. Reservoirs were drained (decisions 19 to 21).
3. Towns were shrunk (decision 22).
4. Farmland was turned back into wild land (decisions 23 and 24).

From 2026-12-02 a whole-world run wrote into fresh folders
beside the real ones (`worldcover_1946_next` and so on) and swapped them in only when it had
finished: one that cleared its folders first had been stopped partway, and left only the lakes and
reservoirs, with no towns or farmland. A whole-world run took about 15 minutes on 2026-12-01. `--region west,south,east,north`
redid one area in under a minute, for trying out a change, and the bake's `--update` then put it
into the packs (decision 4). The 2021 packs were used to capture the [views before the
edits](era_1946/). The modern heights remain available in `terrain-bakes/modern_2021/terrain`.

#### 18. Lakes refilled to their 1946 levels

Six natural lakes were bigger in 1946 than in 2021:

| Lake | Level in 1946 | Area then | What shrank it |
| --- | --- | --- | --- |
| Aral Sea | 53 m | 68,000 km² | Irrigation took its rivers from the 1960s |
| Lake Chad | 282 m | 22,000 km² | The droughts of the 1970s |
| Lake Urmia | 1,276 m | 5,200 km² | Dams and wells on its rivers from the 1990s |
| Great Salt Lake | 1,279 m | 4,000 km² | Water taken from its rivers |
| Lake Sevan | 1,915.5 m | 1,416 km² | Lowered by about 20 m from 1949 for hydropower and irrigation |
| Dead Sea | −393 m | 1,000 km² | Its shallow southern basin dried in 1976 |

Each lake was filled like pouring water in. Starting from a point in the lake, everything joined
to it that ETOPO had at or below the old level became water. A box round the lake stopped the
water running off down a valley: beyond the box, the level dropped with distance (1 m a km,
or 0.2 m for the flat Aral Sea basin) and stopped altogether 30 km out. That way, where the box cut across low ground,
the shore still followed the lie of the land instead of a straight line. Water already in
WorldCover counted as part of the lake up to 10 m above the level: the salt pans in the Dead Sea's
southern basin stood a few metres higher than the 1946 sea, and without this their walls stayed
as stripes of land. Gaps of land up to about 300 m wide, and specks under 1 km², were filled in.
The Aral Sea's islands stayed land, because they stood higher than 53 m. Only the land cover changed;
the heights stayed as they were, so the lake bed lay at today's height under the water.

Four coastal lagoons of the Nile delta were also bigger in 1946, and all lost most of their area to
reclamation and fish farms from the 1950s: Manzala, Burullus, Idku and Maryut. A flood fill
couldn't find them, as filling to sea level would have flooded the whole coast, so they were drawn
by hand (`waterAreas` in the recipe): inside a rough outline traced from their known extent, land
no higher than 2 m in ETOPO (1 m for Maryut) became water, so the shore followed the ground. Towns
and bare sand stayed: the bars and dunes between a lagoon and the sea are low too, and flooding
them first joined Lake Burullus to the sea. The edge of an outline wandered by up to 3 km, as flat
ground low right up to the line had otherwise followed it. They came out at 1,165 km² (Manzala,
about 1,300 then), 523 (Burullus, about 550), 81 (Idku, about 130) and 134 (Maryut, about 200).

#### 19. Reservoirs drained

The recipe listed 62 reservoirs and man-made lakes finished after 1946: Lake Nasser (1970), Lake
Volta (1965), Lake Kariba (1959), the Volga and Dnieper chains, the Siberian reservoirs, the
Euphrates dams, Three Gorges (2003), Itaipu (1984), Guri, Lake Powell (1963) and others. For each,
the recipe gave the dam's position and a box round the reservoir. The tool took the biggest body
of water within 5 km of the dam. If that water reached the edge of the box, the box grew by 0.25°
on that side, up to four times, so a long arm wasn't cut off. Narrow canyon arms, which at 148 m
a pixel can break into separate pieces, were joined across gaps of a few pixels (`bridgePixels`).
Toshka, a chain of separate lakes with no dam, simply had all its water in the box drained
(`allWater`).

Water that was already there in 1946 was protected by a keep list: older reservoirs such as
Rybinsk (1941), Fort Peck (1940) and Lake Mead (1936), the old Aswan reservoir (1902), and natural
lakes next to new reservoirs, such as Lake Hazar beside Keban. If a reservoir's water joined one
of them, it was left alone with a warning to narrow its box. Each reservoir's drained area was
checked against its known area when full. Most came out at 75 to 105%. A few Brazilian reservoirs
and Lake Powell came out at half to two thirds, because 2021 was a drought year there.

#### 20. Drained floors copied from nearby land, not made up

A drained reservoir left a hole in the map, and something had to go in it. Made-up noise had
already looked fake for the ground textures (decision 16), so the floor was filled with real land
copied from round it, by image quilting (`FloorQuilt.cs`). The hole was filled with patches 24
pixels across (about 3.8 km), each copied from land within 40 km. Each patch overlapped the ones
already laid by 8 pixels, and the join ran along the line where the two differed least, so joins
followed natural edges instead of straight lines. The guiding rule was that a patch had to match
the land round it along its edges. A drained valley in the savanna came back as savanna with
gallery forest, and one in the taiga as taiga.

Where each patch came from was saved in `worldcover_1946/patches.csv` (the patch's place, and the
offset to the land it copied). The colour detail used it to copy the matching part of the picture
too (decision 24). The towns and farmland used the same quilting to fill what they took away,
with rules about which land could be copied (decisions 22 and 23).

#### 21. Rivers and valleys under the old reservoirs

**Rivers.** Under every reservoir there had been a river, and the map had to show one. The rivers
were drawn as lowest-cost paths through the drained floor, to the dam:
- from every place where water left the box (a river flowing in);
- from rivers that crossed the dams of reservoirs further up the chain (`linkKm`);
- from points the recipe gave (`inflows`);
- and, if none of those reached halfway, a main river from the farthest arm.

Paths cost more near the old shore, so the river kept to the middle of the valley, and smooth
noise made it bend about every six river-widths. A raw path was a chain of single-pixel steps,
which looked jagged, so each path was then smoothed twice, with each point moved to the weighted
average of the points round it (over about 2.5 river-widths). The longest river was drawn first,
and the others joined it rather than running alongside it. The width came from the recipe
(`riverWidthM`, 500 m for the Nile through the drained Lake Nasser).

**Water colour.** ETOPO had no depth for rivers or refilled lakes, so the game treated water
higher than 25 m above sea level as a lake. A river running down to the sea had switched from
lake colour to sea colour in one step where it crossed 25 m. Water with no depth then faded
smoothly from sea colour to lake colour between 0 and 25 m (`inland_water_m` in the shader).

**Heights.** ETOPO measured the surface of the water, so a drained valley would have kept a flat
floor at the old water level, with the river running along the top of it. The tool carved each
drained valley into a guessed shape: the river dropped in a straight line from the water level
at the reservoir's far end to the river's level just below the dam, and the ground climbed from
the river to the old shore, steeper near the river. It was an informed guess, with no gullies or
terraces. It was written only where it was right to:
- **Mostly floor:** only on height cells that were mostly old reservoir (75%).
- **Not above the level:** not on a cell measured above the water level, which was mostly valley
  side in a gorge narrower than a cell.
- **Within 15 m of the level:** only where ETOPO's water surface was within 15 m of the
  reservoir's level. Guri's box reached down the Orinoco, and carving there had lowered the river
  by 188 m.
- **No lone cells:** in the Three Gorges, a single carved cell next to cells with no data was
  smeared a whole cell sideways by the bake, and flattened a 704 m slope to 158 m. A blended
  height then took a value only where the cells with data carried at least half the blend, and
  lone cells were dropped.

The carved heights were only used down to level 7 (611 m). A deeper level over the reservoirs'
boxes had also changed the mountains round them. On 2026-12-01, 46 of the 58 valleys were
carved. The other 12, Kariba, Cahora Bassa and Lake Powell among them, sat in gorges narrower
than ETOPO's 463 m cells, so the ground below the dam measured as high as the water and there
was no drop to carve.

#### 22. Towns shrunk to their 1946 size

Most of the built-up land WorldCover saw in 2021 was fields, woods or scrub in 1946. The world's
urban population has grown about six times since 1950, and most villages two to four times. The
town step (`TownShrink.cs`) shrank every town in the world:
1. **Village or city.** A built-up point belonged to a city if more than 4 km² was built within
   5 km of it and more than a quarter of the 3 km round it was built. Otherwise it belonged to a
   village or small town.
2. **Villages kept their core.** Each village point was ranked by how densely built the ground
   within 1.5 km of it was, against the densest point within 3 km, with smooth noise for an
   irregular outline. In each region, village points were kept from the top until the region's
   share of village land was reached.
3. **Each city kept its own share.** A city was a group of joined cells (about 0.9 km each)
   counted as city. Its cells were ranked by how near its middle they were (built-up density
   within 5 km against 30 km round, and within 12 km against 60 km), and kept from the top until
   the region's share of that city's own built land was reached. Noise at two sizes, about 3 km
   and 1.3 km, made the kept core's edge ragged.
4. **Filling.** What was taken away became the countryside round it: big pieces were filled with
   patches copied from nearby land with little town on it (at most 25%), in about the same mix of
   farmland, woods and grass as the country round the town. Specks under about 0.9 km² took the
   most common kind of ground beside them.

The shares came from the urban population about 1950 against 2020 (UN World Urbanization
Prospects), divided by about 1.5, because towns were built more densely then. Villages kept more
where houses were of stone or brick and hadn't grown much (Europe, North America), and less where
rural populations had grown two to four times and houses of mud and thatch hardly show from above:

| Region | Each city kept | Villages kept |
| --- | --- | --- |
| Western and central Europe | 35% | 70% |
| Japan; Siberia; Australia and New Zealand | 25% | 50 to 60% |
| Eastern Europe and European Russia | 25% | 60% |
| United States and Canada | 22% | 65% |
| Central Asia; South Africa | 15% | 45% |
| South Asia; South America | 10% | 35 to 40% |
| Southeast Asia; Mexico and Central America | 8% | 35 to 40% |
| Korea; Turkey; Middle East and North Africa | 7% | 40 to 45% |
| China and Mongolia | 5% | 35% |
| Sub-Saharan Africa | 4% | 30% |

For example, Shanghai kept a core about 20 by 10 km, São Paulo one about 15 km across, and Cairo
its old centre and Giza, while their modern suburbs went back to fields. On 2026-12-01, 744,772
km² of the world's 1,080,600 km² of built-up land went back to countryside.

It took seven tries to get there, and each fix answered a problem seen in the pictures:
- **One rank for all built land:** a big city was built solid over its whole core, so all of it
  ranked like its centre. Modern Shanghai kept its whole core. Hence ranking at three sizes.
- **One cut-off for each region:** the biggest cities kept far too much (Beijing about 30 km
  across) and smaller ones lost everything. Hence a share for each city.
- **Village ranks tied:** a village built solid ranked 1 all over, so in sub-Saharan Africa the
  top rank alone was more than the region's share, and no village was kept at all. Hence the
  noise, which broke the ties.
- **Gaps filled with forest:** the first patch laid in a big gap set the kind for the rest of it,
  and round Beijing 70% of the old suburbs became forest on a plain that was farmland in 1946.
  Hence matching the country's mix.
- **A crowd of villages counted as a city:** in the Nile delta a village every kilometre or two
  put more than 4 km² within 5 km of each of them, so the whole delta was one city that kept 7%,
  mostly in its biggest towns, and its thousands of villages vanished. The same happened on the
  North China Plain and in Java. Hence the test for solid building close round.
- **Small towns vanished:** a small town's score peaked in one cell, and scores were blended
  between cell centres, so with the cut-off right at that peak nothing was kept. Shibin el-Kom
  in the delta disappeared. Hence a cut-off halfway to the next cell.
- **Rectangular cores:** blended from 1 km cells alone, a kept core came out as a rounded
  rectangle. Hence the finer noise.

#### 23. Farmland turned back with HYDE

Fields and pasture were the biggest change of all, and no map shows which field existed in 1946.
The nearest thing is HYDE 3.3, the History Database of the Global Environment (Klein Goldewijk
and others, Utrecht University), which maps cropland and grazing land on a 5 arc-minute grid
(about 9 km) for each decade. 1946 was taken 60% of the way from 1940 to 1950, and HYDE's 2020
stood for WorldCover's 2021. HYDE was compared with itself, then against now, never with
WorldCover's areas, because the two counted fields differently (HYDE counted fallow land, and
WorldCover saw village gardens as trees).

**How much went, cell by cell** (`FarmlandShrink.cs`):
- **Fields:** the share of WorldCover's cropland kept in each cell was HYDE's cropland in 1946
  over its cropland in 2020.
- **Land that was already full:** where HYDE had 40% of a cell farmed in 1946, that share started
  to rise towards all of it, and from 60% all of the cell's fields were kept. HYDE spread each
  country's growth in fields over all its cells (see decision 24), so it added fields even where
  the land was already full. North Bihar, 72% farmed in 1946, and Shandong, 64%, had come out
  with round patches of forest in the middle of fields farmed for centuries.
- **Pasture:** what HYDE's pasture and converted rangeland (grazing land made from forest or
  scrub) had gained since 1946 came off WorldCover's grassland, where cleared forest grazed by
  cattle showed, as in most of the cleared Amazon.

**Which fields went.** Each field pixel got a score, and in each HYDE cell the highest scores went
until the cell's share was reached. The cut-offs were blended between cell centres, so no 9 km
squares showed. The score added up, in order of weight:
- **Distance from water** (counted in full from 3 km away): the oldest fields lay along rivers,
  the paddies of the Chao Phraya and the Mekong, and the uplands between were cleared last.
- **Distance from a town of 1946** and **wild land within 3 km** (each counted half): new fields
  were far from towns and next to the forest or scrub they were cut from. Desert counted as wild
  land round fields, since fields in a desert are irrigated, and new.
- **Smooth noise** at two sizes, about 3 km and 0.8 km, so what went had the ragged, patchy edge
  of real clearings.

The distances were measured with diagonal steps on a 1 km grid and blended between grid points;
counted in square steps, the fields kept round each village had come out as blocky plus signs.

**The frontier rule.** Where HYDE said most of a cell's fields were already there in 1946 (at
least half), a field could only go if enough wild land was round it: none at 50%, rising to 30%
of the ground within 3 km at 80%. That kept the Nile delta's old fields, where the palm groves
round every village would otherwise have made each village look like a frontier. Where most
fields were new, there was no such rule. On the Khorat plateau in Thailand the uplands had been
cleared to the last tree, so the only wild land left was the trees along rivers, and the rule had
put every removal in a band round them: the forest came back along the rivers, the wrong way
round.

**Settlements went with their fields.** Where at least 60% of the farmland within 2 km of a
built-up point was being turned back, the point went too: the farm towns of a cleared frontier,
like Rondônia's fishbone towns and the Virgin Lands' state farms, weren't there before the fields.

**Filling.** What was taken away was filled with patches copied from nearby land with little
farmland on it (at most 5%), and for pasture little grassland either (at most 25%), so the copies
were wild land, not other fields.

On 2026-12-01, 4,148,727 km² of fields and 2,406,412 km² of pasture went back to wild land.
For example, Rondônia and Mato Grosso came back as nearly unbroken forest and cerrado, the Khorat
plateau as village fields scattered through forest, and France was unchanged, since HYDE had as
much farmland there in 1946 as now.

#### 24. Hand corrections where HYDE was wrong

HYDE wasn't wrong so much as used at a scale it wasn't made for. It was built to show how much
land each country farmed through history, and its grid was an estimate of where:
- **It started from country totals:** FAO statistics back to 1961, and older estimates from the
  historical literature before that, shared out among a country's cells by population, soils and
  today's farmland.
- **It spread a country's growth over all its farmland:** going back in time, the gap between
  then and now was shared across old and new land alike. Kazakhstan's growth was almost all in the
  Virgin Lands from 1954, but spread over the whole country, one Virgin Lands cell came out 52%
  farmed in 1946. Indonesia's growth was mostly in Sumatra and Kalimantan, so Java looked only 40%
  farmed in 1946, though it was about two thirds farmed by 1940.
- **The 1940s were thinly documented:** the war left gaps in the statistics of much of the world,
  and colonial records covered only some places.

So `corrections` in the recipe overruled HYDE where it clashed with well-known history. Each set
the share of today's fields (`keepFields`) or grassland (`keepPasture`) farmed in 1946 in a box.
`keepPasture` was a share of the grassland WorldCover saw, not of HYDE's count of pasture: in the
Amazon WorldCover sees more cleared grass than HYDE counts as pasture, and the rest of the clearings
had stayed. With none kept, natural grassland inside the outline went too, so outlines kept clear
of it.
With `toDesert`, everything planted in the box went back to bare desert. A box made a straight
edge, so a correction could also have an `outline` of [longitude, latitude] points, following a
real edge of farmland. The share didn't switch on at the edge either: it faded in from HYDE's
own share over about 25 km inside the outline or box, with the width swayed by noise. The
Amazon's correction faded over 50 km instead (`fadeKm`), with its edge wandering between the
outline and 50 km inside it over a few hundred km. At 25 km, its straight sides, hundreds of km
long through land that had all been cleared since, showed as ruler-straight forest edges across
Mato Grosso and Tocantins.
`toDesert` took its outline pixel by pixel, with an edge that wandered 0 to 4 km. Before the
fade and the outlines, the change map (decision 26) showed the Virgin Lands as a band across
Kazakhstan with ruler-straight edges at 49.5° N and 54.5° N, and the Columbia Basin as a
rectangle. Their outlines now follow the border with Russia in the north of the Virgin Lands (the
Russian side was farmed long before 1954), and the Columbia Basin Project from the Columbia to
Connell.

| Place | Today's fields kept in 1946 | Why |
| --- | --- | --- |
| Virgin Lands, northern Kazakhstan (outline) | 25% | About 25 million hectares of steppe ploughed from 1954 to 1960; HYDE kept three quarters |
| Virgin Lands, Kulunda and Altai steppe | 45% | The Russian side, settled and partly farmed from the 1890s |
| Sanjiang plain, Heilongjiang | 15% | The Great Northern Wilderness, drained and ploughed by state farms from the 1950s |
| Hungry Steppe and Karshi Steppe, Uzbekistan | 20% | Irrigated for cotton from 1956 and the 1970s |
| Indira Gandhi Canal, Thar Desert | 15% | Water reached the Thar from the 1960s |
| Shihezi and the Manas plain, Xinjiang | 30% | Farmed by the army's state farms from 1950; HYDE had the plain 47% farmed in 1946 |
| Thal desert, Pakistan (outline) | 25% | Watered by the Thal canals from 1949 |
| Kufra, Libya, and East Owainat, Egypt | none, to desert | Centre-pivot fields from the 1970s and 1990s |
| Western Nile delta (outline) | none, to desert | Reclaimed from 1953 (Tahrir, Nubaria, Sadat City), mostly as orchards; the outline follows the edge of the old fields of Beheira |
| Northern Nile delta marshes (outline) | HYDE's, filled as marsh | Salt marsh until drained and ploughed from the 1950s; what HYDE takes away becomes marsh with salt flats and pools (`fillKind`), not copies of the nearest desert and beach sand |
| Amazon arc of deforestation (outline) | none, fields or grassland | Unbroken forest in 1946, cleared along the roads from the 1960s; HYDE counted less pasture than WorldCover sees cleared grass, so clearings had been left. The outline kept clear of Belém's old farm zone, the Amazon's towns and the natural savannas. It ran a little outside the forest's edge, into the cerrado: down to about 13.3° S in Mato Grosso, where Sinop and Sorriso were founded in the 1970s, up the west bank of the Araguaia (leaving out Bananal Island's natural grassland) and across to the Tocantins along about 8° S, north of Araguaína and western Maranhão. A first outline stopped at about 12° S and cut across Tocantins in straight lines, and the edge of the restored forest followed it. A second one crossed from the Araguaia to the Tocantins at about 7° S and left the forest between the two rivers, cleared after the Belém–Brasília highway of 1960, as farmland; it was moved south to about 8° S, where the forest met the cerrado |
| Southern Roraima settlements | none, fields or grassland | The fishbone road settlements round Rorainópolis and Caroebe, from the 1970s. The savanna round Boa Vista (the Lavrado, part of the Rio Branco–Rupununi savanna) and the campinarana along the Rio Branco were natural and stayed |
| Saudi Arabian plateau | 10% | Centre-pivot wheat from the 1980s; the old oases were small |
| Columbia Basin, Washington (outline) | 50% | Irrigated from 1952; the dryland wheat round it was older |
| Esperance, Western Australia | 10% | Cleared in the 1950s and 1960s |
| Western Australian wheatbelt | 80% | Mostly cleared by the 1930s, though HYDE took back almost all of it |
| Java | all | About two thirds farmed by 1940 and no more since; HYDE had 40% then against over 90% now |
| North China Plain, Yangtze delta, Red River delta, Sichuan basin, Chao Phraya plain | all | Farmed for centuries; HYDE had 30 to 40% then |

The last two rows keep all the fields rather than most of them on purpose. Keeping 95% still took
the 5% beside tree plantations, and they came back as round patches of forest round Shanghai.

The corrections were found by looking, which is how more can be found. `terrain forestpatches`
listed every block of a quarter of a degree that was still mostly fields but where fields or
towns had turned into trees. Its list on 2026-12-01 led to the Chao Phraya plain and to the
change of the frontier rule. HYDE's own numbers at a place can be read straight from its text
grids (see "Why a place looks different from the raw sources").

#### 25. The colour of changed places

The satellite pictures still showed the modern world wherever the ground had changed: a
reservoir's water over a drained valley, a city over 1946 fields, a clearing where the forest came
back. So the colour detail of a changed place was rebuilt (`DetailBaker.cs`):
- **What counted as changed:** a picture pixel was rebuilt if a quarter of the ground under it
  changed, or any of it to or from water. Below that, its own picture still fitted: a 2 km pixel
  with a few new fields in it was mostly the forest it had been. Counting any change at all had
  left all of Rondônia, with a clearing somewhere in every pixel, with no unchanged land to take
  texture from.
- **Copied patches:** where the land had been copied from nearby (`patches.csv`), the pixel took
  the light and dark of the picture where its land came from, against that patch's own average.
- **Copied chunks:** other changed pixels took the light and dark of a chunk of 4 by 4 pixels
  of unchanged land of their own kind nearby, again against the chunk's own average.
- **Brightness from round about:** how bright a changed place was overall came from the average
  of its own kind of ground within 20 km, or, where there was too little of it, from that kind's
  average over a few hundred km.

Only the pattern was ever copied, never the brightness. Copied outright, each patch or chunk had
the brightness of the place it came from: a dry salt lake had come out as a grid of squares, and
the new desert west of the Nile delta as a grid of soft squares 2 km across. Restored forest had
also come out paler than the forest beside it, because it took the average of all the land round
it, pale pasture included. Hence the average of its own kind. On top of that, forest on the colour
map was never more than 1.15 times as bright as the forest within about 180 km
(`ColourTable.cs`).

That wasn't enough in Rondônia, where the forest colour measured nearby is itself pale regrowth
among clearings, and the restored forest in the middle came out 30 to 50% lighter than the
untouched forest on either side. Making it no brighter than the untouched forest fixed the
brightness but kept the yellow of the pale forest colour measured there, so it came out dark olive
among green forest. So each colour channel of the restored forest, as the game drew it (the colour
of forest at each place times its detail), was scaled by the average of the untouched forest round
it over the average of the restored forest round it, keeping its own light and dark. Both averages
varied smoothly from place to place: one target for each 512-pixel blend block had left the
blocks' edges as straight lines of slightly different shade in Pará, and averaging the untouched
forest over only 45 km had left the middle of Rondônia, with none that close, as pale as before.
The untouched forest was averaged over about 180 km, read straight from the cached pixels. Forest pixels where
less than a quarter of the ground had changed keep their own picture, and along Rondônia's old
fishbone roads the 2004 picture shows clearings, which had lined up as rows of pale dots through
the restored forest; those, and any restored pixel, were kept to at most a fifth above the
untouched forest. And a copied
pattern could make a pixel at most a quarter darker or a third lighter than its patch's average:
where few places nearby could be copied from, as in the Hungry Steppe, the same few were copied
again and again, and their brightest spots of salt and bare ground repeated as blotches every
few km.

#### 26. Tools for checking the 1946 edits

Every change could be seen before baking, and every bake compared with 2021:

| Command | What it showed |
| --- | --- |
| `terrain covermap <worldcover> <edits> w,s,e,n out.png` | The land cover of a box, 2021 on the left and 1946 on the right, with a grid every 0.1° |
| `terrain eramap <worldcover> <edits> out.png` | A world map of every change, coloured by kind: water gained or lost, towns gone, farmland to woods, to grass or to desert (`docs/era_1946/changes_map.jpg`) |
| `terrain erastats <worldcover> <edits> out.csv` | For each 3° square, the km² of town, fields, pasture and water that changed |
| `terrain forestpatches <worldcover> <edits> out.csv` | Blocks still mostly fields where fields or towns turned into trees |
| `terrain preview <data folder> out.png w s e n` | A box drawn from the packs |
| [2021 and 1946 game captures](era_1946/) | The same views recorded before and after the historical edits |

Setting `TNS_SHOW_REMOVED=1` before `terrain era --region` painted the fields the farmland step
took away in white instead of filling them. That was how the Khorat bands were traced to the
frontier rule rather than to the score. Pictures of the results are in `docs/era_1946`: lakes and
reservoirs before and after, ten towns, nine farmland places and the game's views of both years.

#### 27. What the 1946 map still got wrong

Some things the tools couldn't do yet, or did only roughly:
- **Land taken from the sea since 1946 was still land:** East Flevoland (1957) and South
  Flevoland (1968) in the Netherlands, and newer reclamations at Tokyo Bay, Singapore, Hong Kong,
  Dubai and Shanghai.
- **Wetlands drained since 1946 were still dry:** the Mesopotamian marshes of Iraq (drained in
  the 1990s, only partly back), Lake Hula in Israel (1951 to 1958), the Ghab valley in Syria and
  much of the Pripyat marshes.
- **Fields abandoned since 1946 were still grass or forest.** The farmland step could only take
  fields away. Much of the former Soviet Union's farmland, abandoned after 1991, was fields in
  1946, as were many of Japan's hill farms.
- **Forest that grew back since 1946 was still forest.** China's hills were largely bare in 1946,
  as were parts of southern Europe.
- **Glaciers** were bigger in 1946 almost everywhere.
- **Fields turned back took the nearest wild land, which wasn't always the right kind.** On the
  Songnen plain in Heilongjiang and in the Ethiopian highlands, the only land near the fields that
  wasn't fields was forest, so the fields that went became forest, where the land had been meadow
  steppe and wetland, or grazing land. Choosing the right kind would have needed a map of natural
  vegetation, which none of the sources had. HYDE may also have taken too many fields there: it
  had the Ethiopian highlands, farmed for thousands of years, only 40% farmed in 1946.
- **The colours** still came from Blue Marble's July 2004, including the seams of its mosaic.
  Blue Marble was stitched from many passes of the MODIS satellite, each a strip a few hundred km
  wide along the satellite's slanted track, taken on different days through different haze, so
  the brightness steps along long straight lines where two strips meet. They showed most over
  plain forest, as in Pará, and faintly in the Sahara, where there was also a band of dust. A
  step evening out the colour detail's 5 to 100 km band where neither the terrain nor the land
  cover explained it (`detailEvenOut`, left in the code, off) was tried on 2026-12-02 and dropped:
  a seam is a sharp step, whose edge is in the fine detail it kept, so the line stayed while the
  land either side was blurred, and in the Congo, which had no seams, it flattened the real
  pattern of lighter river valleys and darker forest between them. Instead, the same day, the
  worst strip in Pará was evened out by hand with a picture patch, which lies over the picture
  without changing it (see "Fixing the colour picture by hand" in the tools README). The strip ran
  from 4.3° S to 10.9° S, about 165 km wide, between 51.6° W and 54.6° W. It was about 12% lighter
  than the forest west of it and 6% to 24% darker than the forest east of it. After the patch, the
  step across both seams was within the 4% that forest with no seam measured, and the straight
  lines were gone from the map. A weaker step further west, about 5% and changing sign along its
  length, was left alone at first, as it couldn't be told apart from the forest's own variation.
  Both turned out to need more. The first patch's sides were traced in 55 km pieces, which bent
  up to 9 km off the seam near 6.3° S, so the step stayed there, and the seam west of the strip,
  measured along the right line, was a steady 5% to 24% from 4° S to 10° S, along BR-163 (the
  game's view of it showed it as a straight line through the forest). The strip was made again
  with straight sides that sat on the steps to within about 2 km, measured only right beside the
  seams (`--seam`), and the seam to the west was evened out from both sides like the ones below.
  Near 10° S that left a pale band down the strip's east side, where the Xingu ran along it: the
  forest right beside the river was darker, so the step measured there was twice the real one.
  After that, a measured pixel had to have only forest within 3 pixels of it, unless too few such
  pixels were left, as among the clearings along BR-163. Three km either side of the seams, the
  step was then within 5% almost everywhere. The exceptions were the strip's east side at 6.4° S,
  where the Xingu crosses it at São Félix and the river and town themselves made a step, and the
  seam west of it at 7.6° S, still about 15% over a stretch too short to show as a line on the map.
  A scan of the big plain regions (the Amazon, the Congo, Southeast Asia, New Guinea, Siberia,
  Canada, the Sahara, Arabia, Australia, Kazakhstan, the Gobi) for long straight steps found two
  more seams that showed on the map, both one-sided, with no strip to outline. Each was evened out
  by two patches meeting halfway at the seam. In Gabon and Cameroon, along 13° E from 1° N to
  4° N, the forest west of the seam was 9% to 35% darker. In the Sahara, along 8.5° E from
  24.5° N to 27.5° N across the brown plateau of the Tassili, the rock west of it was up to 19%
  darker. After the patches, the step at both seams was within about 5%, and the lines were gone
  from the map at 1080p. The Sahara line carried on south to 22.5° N, but there it ran along a
  real fault at the edge of a dark ridge, and it was left alone. A possible seam in Morocco, near
  2.5° W from 30° N to 33.5° N, couldn't be told from the edges of the Atlas and was left alone.
  The BR-163 seam had been in that scan's list too, at 17%, and was passed over among the many
  hits that were real ground. So the lists were sorted again by rule: only lines tilted the way
  the satellite's track runs (within half of it either way), with the same sign of step in every
  band and at least 6%. That left 69 of them. Drawn with the contrast raised, nearly all were
  rivers, mountain fronts, coasts, dunes or snow. Six forest lines were traced. Two, in Quebec and
  in the Congo near 21° E, changed sign from piece to piece, and one in Borneo was the edge of the
  Schwaner mountains. Three in Colombia were seams: averaged along each, the light dropped 9% to
  15% within 2 km of the line, as sharp as BR-163's 11%. They ran along 67.5° W to 68° W from
  3° N to 0.5° S (Guainía), along 71.6° W to 72.2° W from 0.5° S to 3° S (Putumayo), and along
  70.3° W to 70.6° W from 2° S to 4° S (north of Leticia). The darker, more mottled forest there
  hid them more than in Pará, but they were evened out the same way, and three km either side the
  step went from 8% to 35% down to within about 7%. A line in Guyana and Suriname, along 57° W
  to 58.7° W from 5.5° N to 3° S, measured 7% to 11% over 55 km pieces but changed sign at 2° N
  and was within the forest's own 4% over shorter ones. It didn't show in the game even with the
  contrast tripled, and was left alone. Gabon's and the Sahara's patches were made again with the
  final measuring, which ignores forest right beside a river or a clearing.
- **Compression squares.** The forest of Gabon was a patchwork of 2 km squares, bluish and
  yellow. They were in the 500 m picture itself, before any bake or patch: the picture is stored
  as JPEGs, and JPEG works in blocks of 8 by 8 pixels, each close to one flat colour. The blocks
  were everywhere (87% of the world's land stepped more in colour across the 8-pixel grid than
  inside it), but they only showed where the forest was smooth and dark and some blocks came out
  an odd colour, probably from a hazy satellite pass. Counting the blocks well off their
  neighbours' colour found them: 15% of the blocks in Gabon's worst cell, against 1% to 5% in the
  forest round it. Searched for worldwide in smooth, nearly all-forest cells, Gabon was the only
  place where they showed, from the coast to 13° E and from 3.6° S to 3.4° N. A patch over that
  box gave each block the median colour of it and its neighbours and blended smoothly between
  them. Smoothing alone left a foggy rectangle in the game, so the forest's grain was borrowed from
  the forest just east of the box and repeated over it. A first donor, chosen as the cleanest
  forest 2° further east, had half the grain, and the patch's edge showed until the nearest clean
  forest was used instead. A first version also skipped every block touching water and left a row
  of squares along the Ntem river, which the map doesn't draw as water. After that, only blocks
  more than a quarter water were skipped. The Niari valley in Congo, with light rectangles of
  farmland, was left out, and the Ngounié's savanna came out as soft tan bands.

### Why a place looks different from the raw sources

Any place on the map could differ from WorldCover, Blue Marble or ETOPO for one of the reasons
below. To trace one, find what's different in the first column, then check it the way the last
column says. A box round the place, west,south,east,north, works for every command; for example,
the western Nile delta is `29.4,29.8,31.4,31.4`.

To see every 1946 change in the world at once, open `docs/era_1946/changes_map.jpg`, drawn by
`terrain eramap`: blue where land became water, red where water became land, magenta where towns
went, green where farmland became woods, scrub or wetland, yellow where fields became grass, and
orange where ground became bare. Unchanged land is grey.

| What's different | Why | How to check |
| --- | --- | --- |
| Water where WorldCover has land | A lake refilled to its 1946 level (decision 18) | `lakes` in `era_1946.json`; blue on `terrain eramap` |
| Land, often with a winding river, where WorldCover has a reservoir | A reservoir finished after 1946, drained (decisions 19 to 21) | `reservoirs` in `era_1946.json`; red on `terrain eramap`; `terrain covermap` |
| A valley lower than ETOPO | Carved down to the old river (decision 21) | `terrain height data/base/terrain <lat> <lon>` against `terrain-bakes/modern_2021/terrain` |
| A town smaller, or a village missing | Shrunk to its 1946 size (decision 22) | `terrain covermap`: red is built-up; the region's shares in `era_1946.json` |
| Forest, scrub, grass or desert where WorldCover has fields | Farmland turned back (decisions 23 and 24) | `terrain covermap`; a correction in `era_1946.json`; HYDE's numbers at the place; `TNS_SHOW_REMOVED=1` |
| Land that looks like a piece of somewhere nearby | A copied patch filling a gap (decision 20) | The patch's offset in `worldcover_1946/patches.csv` |
| The satellite colour doesn't match in a changed place | Rebuilt from land nearby (decision 25) | Compare the [2021 and 1946 captures](era_1946/) |
| A kind of ground isn't the colour it is on the photo | One colour per kind, averaged over about 30 km to remove shadows (decision 12) | `cover/cover_colours.png` |
| No variety on steep slopes or far in the north | The colour detail fades out there (decisions 14 and 11) | The slope, and whether the place is north of 79.5° N |
| Land and ice beyond 82.8° N | From the heights and Natural Earth's glaciers (decision 11) | `worldcover_arctic` |
| Ground below sea level at 0 m | Heights below sea level were raised to 0 | ETOPO's own height at the place |
| Blurry or blocky at some zoom | A coarser level was kept there (decision 1) | `docs/detail_maps` |
| A straight faint line on plain ground, along a whole degree (seen closer than the game zooms) | Until 2026-12-02, a join between two height files (see "Baking the heights") | Draw it with `terrain preview ... --relief 2`: if it goes with `--relief 0`, it's in the heights |

HYDE's numbers at a place can be read from its text grids, 4,320 values to a row from 180° W and
2,160 rows from 90° N, after 6 header lines. For example, for 26.0° N 85.5° E, the row is
(90 − 26.0) × 12 + 7 = 775 and the value is at (85.5 + 180) × 12 + 1 = 3,187:

```
awk 'NR==775{print $3187}' terrain-sources/hyde_3_3/1950/cropland1950AD.asc
```

That gives the km² of cropland in the cell. A cell there is about 77 km², so 57 km² means 74%
farmed.
