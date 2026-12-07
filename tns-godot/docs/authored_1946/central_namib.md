# Central Namib terrain trial

The trial spans about 330 km along the coast from the lower Kuiseb to the southern dune fields,
with the Naukluft foothills to the east. It builds on the earlier Sossusvlei pass. The authored
palette follows the pale coastal sand and rust-red inland dunes, with quieter colours on the
gravel and rocky foothills. The outlines approximate broad landforms and feather into adjacent
ground. [Namib dune colour study](https://www.sciencedirect.com/science/article/pii/S0169555X06003990)
· [NASA geomorphology overview](https://science.nasa.gov/earth/earth-observatory/sandscapes-of-the-namib-desert-146138/)

## Sources and the 1946 treatment

| Source | Treatment |
| --- | --- |
| ETOPO 2022 and Copernicus GLO-90 | Keep the broad relief of the escarpment and dune field. Present-day dune crests are a geographic approximation because the dunes move. [Namib dune movement study](https://doi.org/10.1130/G23369A.1) |
| WorldCover 2021 with the project's 1946 reconstruction | Use the reconstructed classes for colour and draw sharp land-cover boundaries from the existing tiles. I checked the two versions around Gobabeb and Sesriem. Their sampled land cover showed bare ground and natural vegetation through the sites, with no mapped built-up patch to replace at this resolution. |
| NASA Blue Marble from 2004 | Use local brightness variation only inside the mapped natural formations and on land classified as bare in both cover grids. Before measuring the local brightness baseline, suppress the 1962 Gobabeb research station and the modern Sesriem–Sossusvlei access corridor. The corridor mask is deliberately wider than the road. [Gobabeb research history](https://www.sciencedirect.com/science/article/abs/pii/S0140196312002583) · [Namib Sand Sea nomination and infrastructure map](https://whc.unesco.org/uploads/nominations/1430.pdf#page=189) |
| Coast and water packs | Use the project's existing coastline and water mask for the trial. The Tsauchab and the vlei fill intermittently. The palette treats their broad feature as a dry drainage and pan landscape, without importing a water extent from the 2004 photograph. [NASA overview of the Tsauchab and pans](https://science.nasa.gov/earth/earth-observatory/namib-sand-sea-149130/) |

The comparison checks terrain appearance at gameplay zoom. Historical settlement footprints and
individual dune positions would need dated local maps or photographs.

## Godot comparison

![Expanded authored map and five-pack satellite map at four matched Namib views](central_namib_comparison.jpg)

Both versions store 27 level-8 tiles intersecting the trial window. The authored map shows the
main dune ridges at close zoom, retains the Kuiseb boundary and distinguishes coastal sand from
inland dunes. The satellite map still shows more fine colour variation in the rocky interior.
I warmed the dry scrub and gravel after the first comparison to bring out dry ground without
painting the entire landscape red.

The four matched views ran at 1280 × 720 on a GTX 1070. The authored map recorded 380 streamed
tile reads and 676 MB of graphics memory. The five-pack map recorded 441 reads and 927 MB.
The read counts exclude pinned startup tiles.
