# Sentinel-2 Detail on the Modern Map

This document explains how the selective Sentinel-2 level 8 map (`tns-godot/data/sentinel2_selective_level8`) is processed from raw satellite and land-cover sources into the map shown in-game, followed by the design decisions, explored alternatives, and why each path concluded.

In the game, **F5** opens the installed selective map, and **M** / **Shift+M** step through the Satellite and Global Sentinel-2 comparisons.

---

## Part 1: How the Map Is Built from Raw Sources

The modern ("timeless") map combines four main data sources:
- **ESA WorldCover 2021** provides the land-cover classification at overview resolution (~148 m per pixel), supplemented in the far north by Natural Earth glacier outlines.
- **ECMWF MODIS BRDF climatology (2017–2021)** provides the snow-free yearly and monthly base colours (calibrated to Blue Marble) along with a 1 km white-sky albedo pattern.
- **ESA WorldCover Sentinel-2 RGB composite (2021)** provides 17,821 one-degree land squares (`750x750` pixels each, ~148 m north–south) for sub-kilometre and regional light/dark variation.
- **Shared modern assets** supply heights (ETOPO 2022 and Copernicus GLO-90), procedural close-up ground textures, and monthly snow overlays (2017–2021 NASA `MOD10CM` grids paired with a winter forest-visibility map).

### 1. Snow-Free Base and Satellite Pre-Processing

First, the MODIS climatology is averaged into a typical snow-free year and paired with its 1 km albedo pattern to form the broad colour and coarse brightness base for levels 0 through 6.

Next, the Sentinel-2 RGB squares are processed into two separate brightness-ratio layers (stored as `log2` ratios clamped to ±1, encoded so `128` means no brightness change):

- **Mid-range layer (1–12 km):** Compares each sample against all surrounding land within an ~12 km radius, ignoring water, snow, and unknown ground. This captures broader regional contrast across land-cover boundaries, such as wooded valleys.
- **Fine layer (<1 km):** Compares each pixel's brightness against the average of its own land-cover kind within a ~1 km (`13x13` pixel) window. This captures grain within a field, rock plain, or patch of tundra without bleeding across land-cover borders.

Before either pass computes local averages, a colour-based snow and ice mask excludes bright neutral or blue-white pixels so lingering snow patches do not bake into the snow-free base. Up to 40° from the equator, green reflectance must reach `0.50` and blue must reach `108%` of the stronger of red and green; those thresholds ease down to `0.28` and `90%` by 55°, and green eases further to `0.20` by 67°.

### 2. Combining Layers into Detail Tiles

The terrain baker builds `257x257` sample detail tiles (stored as JPEG quality 85) across zoom levels:

- **Levels 0–6:** Built from the 1 km MODIS albedo pattern. At level 6 (~1.2 km per sample), the Sentinel-2 mid-range layer is blended in by coverage weight and faded out on steep slopes (0.06 to 0.15).
- **Level 7 (~611 m per sample):** Built globally wherever Sentinel-2 squares exist. It starts from the stored level-6 tile and applies the fine layer after subtracting the portion already accounted for by the mid-range layer, preventing double-counting. Levels 6 and 7 are baked whole rather than downsampled from deeper tiles to avoid halos.
- **Level 8 (~305 m per sample):** Built selectively using the game's close-up ground textures as a guide:
  - Land kinds that already have a ground texture (`tree`, `shrub`, `grass`, `cropland`, and `wetland`), along with water and missing land cover, fall back to their upsampled level-7 parent.
  - Land kinds without a ground texture (`bare ground`, `built-up land`, `moss and lichen`, `mangroves`, and `permanent snow and ice`) keep their level-8 Sentinel-2 detail.
  - Mixed footprints blend smoothly according to the share of untextured ground.

A level-8 tile (and its parent chain) is kept only if more than `100 km²` of the tile differs from its upsampled level-7 parent by more than `0.05`. Tiles that drop out fall back to their nearest stored parent in-game.

### 3. Final Assembly and Runtime Overlays

In the final packaging step, the distant surface colour is shipped as the colour pack and the baked detail as its own detail pack, alongside the land-cover, water, terrain height, close-up ground texture, and seasonal/snow overlay folders. At runtime, Godot renders the snow-free base with close-up ground textures and layers monthly colour shifts and seasonal snow on top.

The resulting standalone selective map occupies `2.59 GB` on disk (`12,474` level-8 tiles using `192.43 MB` of stored detail, plus `13,501` level 0–7 tiles). Because the selective rule reads the ground-texture folder and land cover directly, adding a new ground texture or editing land cover automatically shifts where level 8 is kept on the next bake.

---

## Part 2: Design Decisions and Explored Paths

### 1. Splitting Mid and Fine Layers, and Avoiding Double-Counting

The 1 km MODIS albedo pattern missed both 1–12 km regional contrast (wooded valleys, drainage networks) and sub-1 km texture (field grain, dune streaks). Splitting Sentinel-2 into a cross-kind mid layer (level 6) and a within-kind fine layer (levels 7–8) solved both scales without letting land-cover borders bleed into fine texture.

Two adjustments were needed:
- **Overlap removal:** The ~1 km fine layer still contained some 1–12 km variation already added by the mid layer at level 6. Subtracting that overlap at levels 7–8 cut the worldwide double-count from `0.051` to `0.030` log2 RMS.
- **Stopping at level 8:** Level 9 samples are ~153 m apart while the Sentinel-2 source files are ~148 m per pixel, so level 9 detail would add no real information.

### 2. Masking Snow and Ice in the Far North

**The problem:** Early bakes produced bright yellow blotches north of 65°N (such as Taymyr and Yamal). The Sentinel-2 composite contained lingering snow patches and lake ice in areas WorldCover labelled as tundra. Correlation with the snow-free albedo pattern dropped from `0.67–0.82` south of 50°N to `0.25` at 60–70°N and `0.20` at 70–80°N.

**What was explored and concluded:**
- A latitude-eased RGB snow/ice mask was piloted against a hard 55° cutoff across 128 squares. The gradual rule caught coastal snow in British Columbia (`N54W130`) below 55° while preserving bright salt flats (Salar de Uyuni and Bonneville).
- In the Taymyr pilot (`N74E100`), the mask cut level-6 correction RMS from `0.456` to `0.265` log2 (`0.213` to `0.190` in Yamal `N70E070`), while leaving snow-free controls like Finland virtually unchanged (`0.178` to `0.177`).
- Separately, the terrain shader was updated so permanent snow and ice take only brightness (not colour) from detail tiles, eliminating rainbow tints on glaciers.

### 3. Taming Level 8 Storage (Four Paths Explored)

Baking level 8 everywhere produced `33,514` level-8 tiles (`659.31 MB` of level-8 detail alone; `887 MB` total detail pack, pushing the shipped colour and detail packs from `375 MB` to ~`1 GB` together). Four ways to cut that cost were tested:

| Approach | Level-8 tiles | Stored level-8 detail | Outcome |
| --- | ---: | ---: | --- |
| No level 8 (level 7 everywhere) | 0 | 0 MB | Baseline |
| Score-based detector (`0.85` cutoff) | 6,521 | ~153 MB | Explored & retired |
| **Selective untextured-only (shipped)** | **12,474** | **192.43 MB** | **Chosen** |
| Global level 8 | 33,514 | 659.31 MB | Reference |

- **Path A — Stricter keep-rule thresholds or lower JPEG quality:** Measurements showed level-8 variation is spread too evenly across the globe for threshold tuning to work: a 100 MB budget kept only ~25% of the change, and raising thresholds to `0.15 / 500 km²` still left `299 MB` for levels 7–8 while dropping 59% of level-8 change. Lowering JPEG quality to 65 saved 46% but added `0.095` error against a `0.128` signal, and greyscale saved only ~3%. **Concluded:** Neither compression nor blanket thresholds could cut size without destroying the signal.

  ![How the 100 km² keep rule evaluates each tile across levels 4–8](detail_maps/detail_decisions.png)
- **Path B — Cropland-share selection:** Selecting squares with at least 20% cropland (`2,541` squares, ~`104 MB` at level 8) matched early visual wins in Iowa and the Pampas, but left deserts and tundra without detail. **Concluded:** Too narrow.
- **Path C — Perceptual score detector:** Scored every level-8 tile by perceptual lightness gain over dry ground (`>= 0.85`). After the snow mask, it picked `6,521` tiles (`153 MB`). **Concluded:** It picked the wrong places—keeping farmland like Iowa (`39/45` tiles) and the Pampas (`33/99`) where close-up ground textures already supply grain, while dropping lower-contrast deserts and tundra that have no ground texture to fall back on. The detector was kept only as an optional manual override for modders.
- **Path D — Selective untextured-only level 8 (Chosen):** In-game comparisons showed that level 7 plus procedural ground textures already matched global level 8 on farmland, grass, shrub, forest, and wetland. Restricting level 8 to untextured land kinds (deserts, tundra, built-up areas, mangroves, permanent snow/ice) cut level-8 storage by **71%** (`192.43 MB` vs `659.31 MB`) while keeping all `13,501` level 0–7 tiles identical. It came in higher than the earlier `104 MB` 1°-square estimate because the baker evaluates each tile individually: a small rocky ridge, dune strip, or town (>100 km² changed) still keeps a tile that is mostly textured ground.

  ![Why deserts were left without close-up ground textures](ground_textures/deserts_heights_only.png)

### 4. High-Arctic Window Aspect Ratio

**The problem:** Because the Sentinel-2 processing windows are square in degrees, at 76°N (Prince Patrick Island) a window spans four times farther north–south than east–west. Blurry north–south streaks appeared in the high Arctic, and it was suspected the square degree windows caused them.

**What was explored and concluded:** A pilot widened the windows east–west by `1/cos(latitude)` across seven test boxes. Scores barely moved (Prince Patrick median `1.344` before vs `1.343` after) and no visual difference appeared. Captures from before Sentinel-2 existed confirmed the streaks come from the underlying degree-grid colour layers, not Sentinel-2. The windows were reverted to square degrees to match the tested global bake.

### 5. Known Limits

- **Residual Arctic snow:** The colour-only snow mask misses darker, dirty, or partly melted snow, leaving faint patches on Taymyr and Yamal.
- **High-Arctic north–south streaks:** Caused by the underlying degree-grid colour layers; fixing this belongs in the surface colour bake (such as east–west blurring by `1/cos(latitude)`), not Sentinel-2.
- **Grey land east of 180°:** Land just east of the date line (such as Taveuni, Fiji) renders grey; this pre-dates Sentinel-2 and remains untraced.
- **JPEG contrast loss:** Sharp small-scale patterns (such as the streets of Kano) lose some contrast to JPEG compression at level 7.
- **Future size targets:** About `70.5 MB` of selective level-8 storage sits in tiles with under 30% untextured ground (`4,668` tiles), and the `1.1 GB` heights pack remains the largest single pack.
