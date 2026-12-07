# Automatic desert colour test

This test asks whether the bare-ground colour of the authored map can be made from the imagery
without hand-drawn regions, detail areas or ground-material outlines. It covers the whole Sahara
(17.5° W to 35.5° E, 13.5° N to 34° N) and the Namib (11.5° E to 19.5° E, 29.5° S to 17° S) in
one bake. The hand passes it is compared with are the Nile and Namib passes and the Erg Chech pass
in [erg_chech.md](erg_chech.md).

## How the automatic colour is made

The code is in `tools/terrain/TerrainTool/AutoColour.cs`. A palette turns it on with an
`autoAreas` list. The test palette is [auto_colour/test_palette.json](auto_colour/test_palette.json).
It is the authored palette with the Erg Chech region, every detail area and every ground-material
outline removed.

1. **Measured colour.** The July 2004 Blue Marble picture is averaged on a grid of 48 cells per
   degree, about 2.3 km, using only pixels that are bare ground in both the 1946 cover and the
   modern cover. Cells with no such pixels take the colour of the nearest ones, from up to about
   1.3° away.
2. **Library and snapping.** A k-means pass in Lab colour space finds 32 colours for all automatic
   areas together. Each cell takes its nearest library colour. A majority filter over about 11 km,
   run three times, makes each patch a whole landform. The edges between library colours are then
   softened over about 6 km.
3. **Detail.** Brightness relative to its own 9 km average is taken at 192 samples per degree,
   only where the ground is bare in both covers all round. Strength is 1.2, clamped to ±30 %.
4. **Copy-fill.** Ground that was bare in 1946 but has no usable detail today (roads, towns,
   irrigated farms, cover edges) gets detail copied in 12-sample blocks from the nearby unchanged
   block, within about 40 km, that has the same library colour and best continues what is already
   there.
5. The area fades into the world palette over 1.5° in the Sahara and 1° in the Namib. The
   shader's desert grain is damped by the same fade.

Each palette entry has `snap` and `copyFill` switches. The test baked three variants into fresh
folders: continuous colour (both off), snapped colour, and snapped colour with copy-fill.

## Cost

| | Hand passes (v5) | Automatic |
| --- | --- | --- |
| Whole-world authored bake | about 83 s | 119 to 138 s, of which 56 s is the automatic layer |
| Bake peak memory | | 1.8 to 2.0 GB |
| Authored pack | 1,936 tiles, 40.3 MB | 2,579 tiles, 47.4 MB |
| Tile reads, 19 views | 2,212 | 2,323 to 2,351 (five-pack: 2,904) |
| Graphics memory | 788 MB | 788 MB (five-pack: 1,038 MB) |

The extra tiles are the whole Sahara and Namib at level 7. Hand work drops from five bakes for one
4 × 3° box to none for both deserts.

## Results

The captures ran at 1920 × 1080 on a GTX 1070. Each sheet shows, from left to right, continuous,
snapped, snapped with copy-fill, the hand passes and the five-pack satellite map.

![Erg Chech views](auto_colour/erg_chech.jpg)
![Sahara, Tassili and Sahel views](auto_colour/sahara_and_sahel.jpg)
![Kufra, East Oweinat, west of the Delta and North Sinai](auto_colour/changed_sites_and_nile.jpg)
![Namib views](auto_colour/namib.jpg)

- **The automatic colour matches the satellite map closely everywhere in the desert.** The Tassili
  scarps, the dark Eglab and Hoggar rock, the orange ergs, the Erg Chech ridges, the Namib dunes
  and the pale-to-red Namib coast gradient all appear. The hand passes show none of the Tassili and
  give Kufra and East Oweinat a flat grey-brown.
- **No straight edges.** At the continent view the hand passes show the Erg Chech and Nile
  rectangles. The automatic map shows none. The Erg Chech pass's straight edge near 1° E is gone.
- **Modern farms do not appear.** At Kufra, East Oweinat and west of the Delta (Wadi El Natrun) the
  irrigated land is green or dark in the satellite map and plain desert in all three automatic
  variants.
- **Snapping removes measurement blemishes.** The continuous variant has a dark rectangular smudge
  west of the Delta, near the modern farms, where few pixels are bare in both covers. Snapping
  removes it. The snapped variants show no posterized bands or sharpened capture strips at any of
  the 19 views.

  ![The smudge in the continuous variant and its absence after snapping](auto_colour/continuous_smudge_west_of_delta.png)

- **Copy-fill adds little at these views.** It filled 1.45 million samples in the Sahara and 0.28
  million in the Namib, mostly at the edges of bare ground. No copied block is visible as a repeat
  or a wrong-direction pattern at 150 km, and none is clearly better than flat ground either.

## Second round: other deserts, Codex's fixes and a copy-fill holdout

Codex reviewed the first round. It agreed that automatic colour should be the default for exposed
bare ground, with copy-fill opt-in. It found that copy-fill wrote into every unmeasured sample of a
block, including ground that was not bare in 1946, and that a donor of another library colour could
still win. It also found that colours inferred from far away voted as strongly as measured ones in
the majority filter. All three are fixed. Copy-fill now writes only into 1946 bare ground and takes
donors of the same library colour only. Each cell's vote counts by how much unchanged bare ground it
measured. The fixes cut the copied samples in the Sahara from 1.45 million to 0.52 million.

The second round added six areas to the same palette, with a 48-colour library:
[auto_colour/world_test_palette.json](auto_colour/world_test_palette.json). The columns of the
sheets are the authored map before (world palette), continuous, snapped with copy-fill, and the
five-pack satellite map. The whole-world bake took 256 to 278 s, 184 s of it for the automatic
layer, with a peak of 2.0 GB. The pack grew to 4,097 tiles and 66 MB. Over 22 views the tile reads
were 4,855 before, about 5,500 automatic and 7,237 for the five-pack. Graphics memory stayed at
788 MB, against 1,038 MB for the five-pack.

![Arabia](auto_colour/arabia.jpg)
![Australia](auto_colour/australia.jpg)
![Aral Sea, Kyzylkum and Atacama](auto_colour/aral_and_atacama.jpg)
![Taklamakan, Gobi and US Southwest](auto_colour/central_asia_and_us_southwest.jpg)

- **Where the land cover says bare, the method works everywhere tested.** Arabia, the Rub al
  Khali, the Taklamakan, the Alashan Gobi, the Atacama and Lake Eyre all come close to the satellite
  map. The Sinai and Arabia areas overlap from 34° E to 35.5° E and join without a visible line.
- **Where desert is mapped as shrub or grass, it fails.** Most of the Australian interior, the US
  Southwest, the Kyzylkum and the steppe round the Aral Sea are shrub or grass in the land cover. They
  keep the olive world colour, and only their scattered bare patches take the measured colour. In the
  Simpson this gives red blotches in a green desert, which is worse than before. Measuring shrub and
  grass the same way is the next step: those classes need the colour of the ground showing through.
- **Snapping removes bright outliers.** The continuous variant shows white blotches of snow on the
  Andes volcanoes beside the Salar de Atacama and salt flats north-west of the Aral Sea. Snapping
  removes most of them. Snapping does not remove a muddy patch in the northern Kyzylkum, where bare
  ground is sparse and the colour comes from far away. The vote weighting does not remove it either.
- **The box fade is still visible over Iran.** Where the Arabia box ends at 33° N and 60° E over
  ground the world palette colours differently, the continent view shows a faint rectangle.
- **The Aral Sea is the 1946 sea in every map.** The colour only touches ground that was bare in
  1946, so the exposed seabed never feeds the measurement.
- **Two land-cover gaps show up, not colour gaps.** Las Vegas is grey built-up ground in every
  authored map, although the city was small in 1946. The Imperial Valley farms are correct for 1946.

### The imagery seam

The project's only desert picture patch covers 7° E to 9° E and 24.3° N to 27.6° N. The satellite
map uses the patched picture, and the automatic layer reads the raw one. Inside the patched span the
raw seam does not show in either variant. North of it, along about 8.9° E, the raw colour has a
faint straight tone step, and snapping keeps it as a straight boundary between two library colours.
It is too faint to see in the game at 150 km, but it shows that snapping alone does not remove a
seam. Seams still need detecting or patching.

### Copy-fill holdout

A 0.4° box of measured detail was hidden in five deserts, filled by copy-fill and compared with what
was hidden. The Australian box had almost no bare ground and is left out.

| Holdout | RMS of fill | RMS of flat ground | Detail strength, filled / hidden | Correlation |
| --- | --- | --- | --- | --- |
| Erg Chech dunes | 0.077 | 0.061 | 0.052 / 0.060 | 0.09 |
| Namib dunes and valley | 0.128 | 0.119 | 0.062 / 0.116 | 0.13 |
| Rub al Khali | 0.010 | 0.008 | 0.007 / 0.008 | -0.06 |
| Taklamakan | 0.041 | 0.038 | 0.025 / 0.038 | 0.18 |

![Hidden detail and its fill, side by side: Erg Chech, Namib, Taklamakan, Rub al Khali](auto_colour/holdout_detail.png)

The fill is never closer to the truth than flat ground, and it carries the dune direction only
weakly. In the Namib it loses the real valley and invents its own banding. It is never stronger
than the real detail, so it does not sharpen anything. In the game at 150 km the filled boxes are
hard to find. Copy-fill is safe for small changed sites such as farms and towns, where the other
choice is flat ground. It cannot rebuild a landform.

![The holdout boxes and the Kyzylkum and Delta views after the fixes](auto_colour/holdouts_and_fixes.jpg)

## Third round: shrub and grass

The second round left every desert mapped as shrub or grass with the olive world colour. The third
round measures shrub and grass the same way as bare ground, so their colour includes the soil that
shows through. Codex reviewed the plan first, and its changes are in.

- **Each class has its own library.** Bare, shrub and grass each get 48 colours, fitted from every
  area except the held-out one.
- **A class's colour is measured only where every land-cover pixel under the 500 m picture pixel
  is that class, then and now.** A field or road inside the footprint no longer passes.
- **Where a class was not measured nearby, the palette colour stays.** Each class carries a
  confidence that is 1 within about 20 km of a measurement, 0.5 within about 75 km and 0 beyond.
- **Detail is relative to the same class.** Brightness detail of shrub and grass is taken against the
  local average of the same class, so a shrub patch beside bright sand is not darkened twice.
- **The close-up colour follows.** Up close the shader used to replace baked colour with the
  half-degree class palette except on nearly pure bare ground. It now keeps the baked colour where
  bare, shrub and grass together make up most of the pixel, and the measured colours also go into the
  class palette. Field and wetland edges still come from the class palette.
- **Copy-fill is off** for the comparison.

The areas are those of the second round, with Australia grown to the whole continent so its edges
lie at the coast, and the Iberian interior added as a held-out farming and scrub site. The palette
is [auto_colour/vegetation_test_palette.json](auto_colour/vegetation_test_palette.json). The bake took
about 300 s with a peak of 2.0 GB. The pack grew to 4,467 tiles and 74 MB. Over 18 views the tile
reads were 3,695 before, about 4,030 automatic and 5,554 for the five-pack. Graphics memory stayed at
788 MB.

![Australia](auto_colour/vegetation_australia.jpg)
![Sahel and Iberia](auto_colour/vegetation_sahel_iberia.jpg)
![US Southwest, Kyzylkum, Namib and Erg Chech](auto_colour/vegetation_others.jpg)

- **Australia now looks like Australia.** The interior turns red at the continent, country and
  closest views, and the Simpson's red soil carries through its scrub. The Great Sandy Desert and Lake
  Eyre match the satellite map closely.
- **The US Southwest, the Kyzylkum steppe and the inland Namib** take the browns and tans of the
  satellite map instead of the world palette's olive. The Erg Chech control is unchanged.
- **Grey-green streaks in the Simpson come from the measurement.** At the closest view the Simpson
  shows grey-olive streaks where the satellite map is evenly red. The measured grass colour itself
  has them, so filling and snapping do not cause them. They are probably swale vegetation in the
  July 2004 picture. The five-pack colour is more even, and the reason is not known yet.

  ![Measured bare, shrub and grass colour round the Simpson](auto_colour/simpson_measured_bare_shrub_grass.png)

- **The Sahel barely changes.** The Sahara area's fade begins at exactly 13.5° N, so the Sahel
  south of it keeps the palette. North of it a soft band runs east to west where measured tan meets
  palette green. The measured areas need to reach well into the savanna, or cover the world.
- **The held-out Iberian site keeps its field edges.** La Mancha's fields still come from the class
  palette and stay sharp. The scrub and grass take a reddish brown that is redder than the satellite
  map's olive brown. That happens in the continuous variant too, so snapping does not cause it.
- **Area edges are still visible.** A dark band runs north to south near 67° E in the Kyzylkum,
  inside the eastern fade of its area, and the measured scrub colour west of 7° W in Iberia stops
  inside the fade. Fades between measured and palette colour are the main blemish left.
- **Snapping makes little difference for vegetation.** The continuous and snapped variants are
  almost the same at every view.
- **Vegetation detail is worth having.** Brightness detail from shrub and grass gives the Great Sandy
  Desert, the Simpson's edge and the Mojave the texture the satellite map shows. Without it those
  areas are soft.

  ![Snapped colour with and without shrub and grass detail](auto_colour/vegetation_detail.jpg)

### Codex's review of the third round

- **Default use:** automatic colour should be the default on well-measured bare ground. For shrub
  and grass it should be continuous colour with vegetation detail in the dry regions tested, with
  a worldwide trial before it becomes the default. The detail comparison above used snapped
  colour, so that exact combination still needs one bake.
- **Shader confidence:** it takes the most confident class, so nearby bare-ground measurements
  can damp the procedural variation on grass that has no measured detail. Codex suggests weighting
  the confidence by the class shares in view, and driving the damping from detail coverage.
- **Fades:** to confirm they cause the Sahel and Kyzylkum bands, move one area edge and capture the
  same view again. The lasting fix is a coarse colour per class that is shared across area edges,
  blending toward the palette only where measurements become unreliable. Wider rectangular fades
  only spread the band. Overlapping areas also switch abruptly, because the strongest area wins.
- **Simpson streaks:** the saved "measured" image is already smoothed and filled. Comparing the raw
  July pixels, the accepted grass footprints and the sample counts at one streak would show whether
  it is real swale vegetation, a bias toward denser grass, or colour borrowed from far away. After
  that, compare another month.
- **Iberian red:** trace one red scrub patch from its source pixels to the rendered frame before
  correcting anything. A general hue correction would put the Australian result at risk.
- **Before worldwide use:** check a wet savanna and a cool grassland across seasons, check a known
  imagery seam, and check that one historical cover edit touches the same tiles as a clean bake.

## Fourth round: Codex's fixes

The fourth round makes the changes Codex asked for before a wider trial and bakes the recommended
combination: continuous colour, shrub and grass detail, and no copy-fill.

- **The shader's two jobs have separate inputs.** The ground material map
  (`ground_materials.png`) gains an alpha channel that says how sure the measured colour is. Each
  measured class counts by its share of the 1946 ground in the cell, so a cell of well-measured
  sand with a little unmeasured grass is mostly sure, and a cell that is mostly unmeasured grass is
  not. Blue now says how much of the ground has measured brightness detail, and only blue damps the
  shader's own variation. The shader keeps baked colour on bare, shrub and grass when the alpha
  channel is there. Older packs have no alpha channel and draw exactly as before.
- **The base under the areas is the coarse measured colour.** With `autoBase` set, the classes in
  `autoBaseClasses` take their colour from the measured colour table of the satellite surface
  (about 28 km cells, from the same July 2004 imagery) instead of the palette. That applies under
  each area and fades into the palette over `autoBaseMarginDegrees` (5) outside it. An area's fine
  colour then fades into a coarse version of itself rather than into a different colour.
- **Overlapping areas blend.** Each area counts by its share of the summed fade weights, and the
  total is that sum up to 1. Two crossing fades always add to 1, so there is no dip between them.
  A first version took the stronger fade as the total, and that left a line down the Sinai where
  the Sahara and Arabia areas cross. It is fixed.

The first bake applied the coarse base to bare, shrub and grass only. It showed that the base was
right, and that the base has to cover the other classes as well:

![Coarse base under bare, shrub and grass only](auto_colour/coarse_base_measured_classes.jpg)

- **The Kyzylkum band near 67° E is gone**, and the Mojave and the edges of Australia now look
  much more like the satellite map.
- **Fields stood out.** 1946 cropland in the Sahel, Iberia and the Kyzylkum kept the palette's pale
  crop colour, now surrounded by darker measured ground. In the Sahel these show as cream blotches
  exactly where the reconstruction keeps fields (checked with `terrain covermap`). The default class
  list therefore takes tree, shrub, grass, crop, bare, wetland, mangrove and moss from the coarse
  base. Built-up land, water and snow stay with the palette, because their 1946 look is the point
  of the palette.

### Moving an edge

To check whether the fade causes the soft Sahel band, the Sahara area's south edge was moved from
13.5° N to 11° N and the same views captured again (first bake, coarse base under bare, shrub and
grass).

![The Sahel with the Sahara area's south edge at 13.5° N and at 11° N](auto_colour/fade_check.jpg)

- **At country views the band is gone with either edge.** The coarse base carries the change from
  tan to green that the satellite map shows, so the area's edge no longer marks a colour change.
- **Close up, the fade still shows a little.** At 13.5° N, 150 km, the view inside the fade has dark
  olive shrub patches. With the edge moved south the same ground takes the fine measured colour and
  looks closer to the satellite map. The coarse colour of a class differs from its fine colour by
  enough to see close up. That is small next to the old band, and only an area big enough to put
  its fades in empty ground would remove it.

### The final bake

![Coarse base under every natural class and crop](auto_colour/coarse_base_all_classes.jpg)

- **Iberia, La Mancha, the Mojave, the Kyzylkum and the Sinai now closely match the satellite
  map.** La Mancha's fields keep their edges from the land cover, and the red Iberian scrub of the
  third round is gone. The scrub's fine colour is the same as in the third round, so the red was
  probably the contrast with the palette's pale crop and green woods. One patch has not been traced
  from source pixel to frame.
- **The Simpson's grey-green streaks are gone.** They are probably grass whose fine colour was only
  partly sure, blended toward the palette's grey-olive grass. With the coarse base under it, the
  same blend leans toward measured red-brown grass. The raw July pixels at a streak have not been
  checked.
- **The Nile Delta and the Sinai overlap** take the satellite map's dark fields and show no line.
- **The Erg Chech control is unchanged.**
- **The savanna south of 12° N is still paler than the satellite map.** That ground is 1.5° outside
  the Sahara area, where the coarse base is still fading into the palette. Measured grass there is a
  dark olive (#4e502a in the satellite map's class colours) and the palette's grass is a pale
  #939261. The difference is between the imagery and the palette, at the outer edge of the margin,
  and only a base that covers the world would remove it.

The palette is [auto_colour/coarse_base_test_palette.json](auto_colour/coarse_base_test_palette.json).
The bake took 309 s with a peak of 1.8 GB, and the pack is 4,475 tiles and 74.6 MB, the same as the
third round. Over the 18 third-round views the tile reads were 4,033, against 5,489 for the
five-pack. Graphics memory stayed at 788 MB, against 1,038 MB for the five-pack.

## Fifth round: today's cover and automatic seam evening

### Fine colour from today's cover

The fine colour of a class used to come only from pixels that had that class in both the 1946 and
today's cover. It now needs only today's cover, as the coarse base does. The picture shows today's
ground, so today's cover is what says which class a pixel shows. A field that was desert in 1946
shows crop, not desert, so it is still left out. A 1946 field that is desert today now counts as
desert. The colour is still drawn wherever the 1946 cover has the class, and the class shares
that weight the colour confidence still follow the 1946 cover. The fine detail still needs the
same class in both covers, because detail copies today's texture onto the 1946 map.

### Why seams showed in the automatic colour

The satellite map hid the Tassili seam at 8.5° E because the hand picture patch lies over it.
The automatic colour read the raw picture without the patch, so the seam's step came back. The
detail layer then sharpened it: it measures brightness against a 9 km average, and a straight
step turns into a light strip on one side and a dark strip on the other. Across the Tassili seam
the automatic colour stepped by 12 % to 29 %, against 0 % to 5 % in the satellite map. The faint
straight lines in Libya are the same kind of seam, with no hand patch at all.

### Finding and evening seams automatically

The automatic layer now reads the picture with the recipe's picture patches laid over, and then
evens out every seam it finds. The code is in `tools/terrain/TerrainTool/SeamEvening.cs`, and the
palette switch is `autoSeams` (on by default).

1. **Finding.** The picture is read in strips 15° wide. For each class (bare, shrub, grass) the
   brightness step across every pixel is measured over 2 to 13 pixels, using only pixels of that
   class in today's cover. Steps are gathered into 1° bands of latitude at slants from −0.5 to
   0.5 pixels of longitude per pixel of latitude. A band counts when the median step is at least
   3 % and at least 70 % of its rows agree in sign. Bands that line up for at least 3° become a
   seam. A seam is a long straight line at a satellite track's slant with the same class on both
   sides, so a dune edge, a wadi or a plateau rim rarely qualifies.
2. **Leaving real edges alone.** A line found this way can still be real ground: an
   escarpment, a range front or a valley side can run straight for hundreds of kilometres. So the
   heights from ETOPO are read 3 to 24 km either side of the line. A line is left alone when the
   median height difference across it is at least 60 m and 70 % of its length is higher on that
   same side (an escarpment), or when
   the heights either side differ by 150 m or more on average (mountains, where light follows
   slopes, shadow and snow).
3. **Tracing.** Along the line, each group of 4 rows finds the strongest step within 12 pixels,
   and a running median keeps the trace within 8 pixels of the straight line.
4. **Evening.** In every row the change sits on the pixels that make up the step itself, found by
   taking the largest same-direction jumps in brightness until the step is used up. Away from the
   line the two sides are raised and lowered by half the step each, tapering to nothing over
   50 km. The seam's ends fade over 0.5°. Only brightness changes, not hue.

An earlier version cut the step at the traced line itself. Where the line followed a real dark
ridge south of 24.5° N, that cut drew a new bright line down the ridge. Spreading the change over
the jumps that make up the step removed it.

In a test area over Libya and the Tassili (3° E to 28° E, 18° N to 33° N) the finder found 17
seams, 6,529 km in all, in about 3 seconds. The full bake gave the same steps:

![Seams before and after evening](auto_colour/seam_evening_auto.jpg)


| Seam | Satellite map | Automatic colour before | Automatic colour evened |
|---|---|---|---|
| Tassili, 26° N 8.5° E | 0 % to 5 % | 12 % to 29 % | 0 % to 10 % |
| Libya, 20° E (no hand patch) | 2 % to 8 % | 2 % to 10 % | 0 % to 3 %, one stretch 6 % |

The step is the mean brightness east of the line against west of it, in bands of 120 screen rows,
in 150 km views. Plain ground away from any seam was unchanged. Part of the Tassili gain comes from
the hand patch, which the automatic layer now reads too; the Libya line has no patch, so its gain
is the automatic evening alone.

Over all automatic areas the finder found 135 lines in 17 seconds. Without the height check, several
of the largest were plainly real: the Afar escarpment (42 %), the Namib's Great Escarpment, the
Andes front, the Red Sea hills and the Sierra Nevada. With it, 32 were left alone and 103 seams,
37,061 km in all, were evened: 50 in bare ground, 47 in grass and 6 in shrub, most of the grass in
inland Australia. The bake took 360 s with a peak of 2.0 GB, and the pack is 4,475 tiles and
74.5 MB, as before. Across the 23 earlier test views the picture changed by 0.6 % or less on
average, so the switch to today's cover and the evening left everything else alone.

### What the seam check showed afterwards

- **The steps are the same in every month.** Blue Marble's June, July and August 2004 pictures
  at 2 km were measured along all 135 lines. Almost every line has the same step, on the same
  side, in all three months. So these seams do not come from one pass or one day's haze: they are
  built into how every monthly composite was made. A median of several months would not remove
  them.
- **Most of the Australian grass lines are real ground.** Eight of the 47 were looked at in
  500 km views. They follow floodplains such as the Paroo and Warrego, the edge of the dark
  vegetation in the Gibson Desert, and cleared farmland in Queensland and Victoria. Evening them
  flattens real contrast. The height check does not catch them, because they are flat.
- **From far away, a seam's two sides still differ.** The evening removes the step at the line,
  but each side of a seam keeps its own tone across its whole width. From 800 km and more away,
  the seam shows as a soft border about 100 km wide between two tones.

## Not settled by this test

- Outside the measured areas and their margins the colours are still the palette's. The coarse base
  could cover the world, which would leave the palette only for places where 1946 differed and for
  built-up land, water and snow. That has not been tried.
- All colour comes from one July image. That suits deserts, but it is northern summer and southern
  winter, so cool grassland and wet savanna show one season, not a typical one. Choosing the season
  the map should show comes before any worldwide use.
- Inside a fade, close views still show the coarse colour of a class, which differs a little from
  its fine colour.
- The Aral shoreline was not checked against a dated map, and no GeoJSON edit was rebaked.
- The libraries change whenever areas are added, so rounds are not an exact control for each other.
  Codex suggested freezing them before adding areas.
- Without outlines, no ground is marked sand or rock, so the close-up sand and rock textures do not
  appear in the measured areas. The library colours could choose them instead.
- Whether the colour is right for 1946 rests on the land-cover reconstruction. The 2004 colour of a
  class is measured where today's cover has it and drawn where the 1946 cover has it; the 2004
  texture is used only where the class is the same in both covers.
- The seam finder only looks inside automatic areas, and only for long straight steps with the
  same class on both sides. Short seams, seams along a class edge and seams across water are left.
