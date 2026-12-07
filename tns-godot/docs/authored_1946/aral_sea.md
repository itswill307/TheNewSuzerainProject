# Aral Sea regional pass

This pass covers the Aral basin from eastern Ustyurt to the Aral Karakum sands, with the lower Amu
Darya in the south. The [regional palette](../../tools/terrain/recipes/aral_1946_region.json) contains
the entries for the combined bake. The local preview uses the four-pack authored renderer.

The revised palette darkens dry steppe and weathered ground so the lighter limestone and gypsum
formations stand out on Ustyurt. The western escarpment uses darker rock tones, and the Karakum
keeps warmer sands. These are art choices informed by the geology. The landform outlines are
approximate and feather into their surroundings. The fine colour goes to level 8 where the raw
imagery adds visible texture. [Ustyurt geology](https://whc.unesco.org/document/195373#page=844) · [Aral Karakum landforms](https://cawater-info.net/bk/water_land_resources_use/english/english_ver/pdf/aral-sea-encyclopedia.pdf#page=30)

## Source decisions

| Source | 1946 treatment |
| --- | --- |
| Historical mapping and the project's 53 m Aral reconstruction | The [1950s map](https://www.unescap.org/sites/default/d8files/event-documents/ESCAP-2022-WP-Aral-Sea-central-Asian-countries-climate-change.pdf#page=20) and [pre-regression lake map](https://pmc.ncbi.nlm.nih.gov/articles/PMC10317995/) support the full basin and separated islands. The [era recipe](../../tools/terrain/recipes/era_1946.json) uses a reconstructed shoreline at 53 m. This is the water outline used by the preview. |
| ETOPO and Copernicus elevation | Keep the broad plateau, gullies, and escarpment relief as a physical approximation. The baked lake and cover edits supply the historical water surface. Precise shore microrelief and individual dune crests remain approximate. |
| WorldCover 2021 and the 1946 land-cover edits | Use the historical cover result to distinguish water, scrub, reeds and fields. The regional palette colours the delta's existing classes. Historic floodplain channels and individual settlement footprints need separately georeferenced evidence. |
| NASA Blue Marble from 2004 | Use local brightness variation on mapped limestone and dunes where both cover maps classify the ground as bare. The raw imagery stays out of the southern delta and the reconstructed lake bed. This avoids importing the drying shoreline and new salt desert. [Blue Marble](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/) · [Aralkum desiccation study](https://agupubs.onlinelibrary.wiley.com/doi/full/10.1029/2022JD036618) |
| Kungrad–Beyneu railway | The [railway operator's history](https://railway.uz/en/gazhk/istoriya_zheleznykh_dorog/?VOICE=Y) dates the line to 1972. Mask its approximate corridor in the raw imagery with a wide, feathered buffer. This filter acts on imagery brightness. |

## Comparison

![Initial Aral palette, revised palette, and satellite map at five matched views](aral_tonal_comparison.jpg)

The revised colours separate the exposed formations more clearly and blend into the neighboring
steppe at the western edge. The satellite surface shows an angular colour patch southwest of the
delta, where the authored surface uses the historical cover palette. The Karakum still reads
softer in the authored version because much of its cover is classed as grass or shrub and only
the named persistent bare areas use photographic texture.

The authored pack stores 75 level-8 tiles intersecting the palette bounds. The satellite detail
pack stores 182 there. Both use about 305 m spacing north–south at that level. Across five matched
Godot views at 1280 × 720 on a GTX 1070, the revised authored preview recorded 683 streamed tile
reads and 763 MB of GPU memory. The five-pack map recorded 860 reads and 1,012 MB. The read counts
exclude pinned startup tiles.

[First regional pass alongside the original world palette](aral_comparison.jpg)

## Local preview

From the directory containing the Godot project, use:

```powershell
godot --path . -- --authored-surface --data-base=.godot/aral-tonal-pass/preview-data
```

The revised preview uses the existing height, cover, water, ground textures, and satellite packs.
**M** switches to the satellite comparison. The first Aral bake remains available at
`.godot/aral-trial/preview-data`, and the project's regular launch uses the shared authored pack.

For the combined bake, append the regional palette's `regions`, `detailAreas` and
`groundMaterials` arrays to the shared authored palette. Use the same surface recipe and a fresh
output folder. The revised preview was baked from that merge. Its tile index, material mask,
detail settings, and imagery exclusions match the first Aral bake.
