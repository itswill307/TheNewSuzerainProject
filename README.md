# TheNewSuzerain

TNO + Suzerain.

The game is being built in Godot 4.7 (.NET). What's here:

| Folder | What it is |
| --- | --- |
| `tns-godot/` | The Godot project: the folding world map, its terrain and the tools that make the terrain. Start with `tns-godot/README.md`. |
| `thenewsuzerain_notes/` | Design notes on the game's countries, regions and UI (an Obsidian vault). |
| `terrain-sources/` | Terrain data acquired from providers, including downloaded lower-resolution views and unpacked archives. |
| `terrain-derived/` | Reusable inputs made by the terrain tools, including converted imagery, land-cover edits, and the Sentinel-2 fine and mid layers. |
| `terrain-bakes/` | Comparison maps, regional pilots, and their recipes, measurements, and captures. |
| `tns-godot/data/` | Installed game packs and links to the maps available for comparison in Godot. |

Download the baked terrain and ground textures from GitHub Releases. See the [Godot install instructions](tns-godot/README.md#running).

The earlier Unity version of the project is kept on the `unity` branch.
