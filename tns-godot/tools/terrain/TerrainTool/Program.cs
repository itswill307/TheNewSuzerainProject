using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

public static class Program
{
    private const string Usage = """
        Terrain tool for The New Suzerain.

          terrain bake <recipe.json> [--clean] [--update w,s,e,n] [--changed] [--record] [--output folder] [--threads N] [--quick]
              Build a terrain pack from the elevation sources listed in a recipe.
              --update rebakes that box (widened to whole 2.8 degree tiles) into the existing
              pack, after a change to the sources there, and leaves the rest alone.
              --changed finds the boxes itself: whatever sources changed since the last bake
              (each bake writes its sources down in inputs.txt in the pack). --record writes them
              down without baking, for a pack that already matches them.
              --clean removes the tiles already in the output folder first.
              --quick (here and for surface) compresses tiles with zlib's normal effort, much
              faster for files about 5% bigger: for trying things out, not for released packs.
              --output writes somewhere other than the recipe says, so the pack in use stays
              usable until the new one is finished.

          terrain surface <surface recipe.json> [--clean] [--recolour] [--region w,s,e,n] [--update w,s,e,n] [--changed] [--record] [--threads N] [--quick]
              Paint the ground: build the land cover, colour and water packs from land cover data
              and a colour picture. --recolour measures the colours of each kind of ground again.
              --region only paints that box, into empty folders, to try settings quickly.
              --update rebakes that box (widened to whole 2.8 degree tiles) into the existing
              packs, after a change to the data or settings there, and leaves the rest alone.
              --changed finds the boxes itself, from what the inputs changed since the last bake
              (written down in inputs.txt in the cover pack): the usual way after terrain era.

          terrain timeless <timeless recipe.json> [--retone] [--months] [--pattern]
              Make the colour picture of a typical year without snow (timeless.png) from the
              ECMWF albedo climatology (download_brdf_climatology.ps1, then
              prepare_brdf_climatology.ps1), for a surface recipe's colourImage. --retone fits
              the tone curve again from the recipe's toneReference; --months also draws each month.
              --pattern instead makes the sharper picture for detailImages: timeless.png times
              the light and dark of the 1 km albedo (the recipe's "pattern" folder).

          terrain colourpack <colour folder> <detail folder> <output folder> [cover folder] [--level8-tiles selected.csv]
              Join a colour pack and a detail pack into one colour pack (.tnsg), with the cover
              folder's cover_colours.png: the fourth pack, next to heights, cover and water.
              With --level8-tiles, keep all patterns through level 7 and the listed level 8 patterns.

          terrain authored <surface recipe.json> <palette.json> [--output folder] [--threads N]
              Bake a separate surface-authored pack from historical land cover and an artist's palette.
              The destination must be new. The game's --authored-surface option selects this pack.

          terrain era <era recipe.json> [--no-towns] [--no-farmland] [--region w,s,e,n] [--from towns|farmland] [--changed] [--record]
              Make edited copies of the WorldCover files for another year (such as 1946), with
              lakes refilled to their water level of the time. The surface recipe reads them
              through "landCoverEdits" and "elevationEdits". --region redoes only the land
              cover squares in that box (and every lake and reservoir it touches), for checking
              a change in a minute; run the whole world once before a real bake.
              --from redoes the whole world from that step on, starting from the results the
              last whole-world run kept of the steps before it (farmland alone takes about 5
              minutes, against about 15 for everything).
              --changed compares the recipe with the one the last run used and redoes only what
              changed: changed lakes, reservoirs and corrections by region, changed town or
              farmland settings with --from. --record keeps the recipe without running.

          terrain index <pack folder>...
              Write the list of tiles a pack holds (tiles.idx), which the game reads at start-up
              instead of listing every folder. Bakes write it themselves; this is for packs
              changed by hand, such as a mod.

          terrain eramap <worldcover folder> <edits folder> <out.png>
              Draw a world map of everything "terrain era" changed, coloured by kind: blue land
              to water, red water to land, magenta towns gone, green farmland to woods, yellow
              fields to grass, orange to bare ground. Prints the km² of each kind.

          terrain covermap <worldcover folder> <edits folder> <west,south,east,north> <out.png>
              Draw the land cover in a box, WorldCover on the left and the edited copy on the
              right, with a grid line every 0.1 degree: to trace corrections and check edits.

          terrain forestpatches <worldcover folder> <edits folder> <out.csv>
              List the quarter-degree blocks that are still mostly fields but where fields or
              towns turned into trees: round patches of forest in old farmland.

          terrain preview <data folder> <out.png> <west> <south> <east> <north>
                          [--heights pack] [--width 1600] [--relief 0.5]
              Draw a region from the cover, surface and water packs in a folder (such as
              data/base), lit like the game, without starting it.

          terrain info <file.tif | tile.tnsh | pack folder>
              Describe an elevation file, a single tile, or a whole pack.

          terrain height <pack folder> <latitude> <longitude>
              Print the ground height a pack gives at a place.

          terrain export <pack folder> <out.tif> <west> <south> <east> <north> [--level N]
              Save a region of a pack as a GeoTIFF height image, to inspect or edit.

          terrain coveredit <surface recipe.json> <west> <south> <east> <north>
              Copy the land cover files round a box into the recipe's "landCoverEdits" folder, to
              repaint; then terrain surface --update bakes the area from them.

          terrain seasons <surface recipe.json> <out folder> [--months 1,7] [--region w,s,e,n;...] [--far-cells 2] [--place]
              The colour of each month: how much each kind's colour changes (kind_MM), what the kinds
              miss in each place (adjust_MM) and the distant colour's change (far_MM). All twelve
              months of the whole world unless told otherwise. --place adds the picture's own
              change pixel by pixel (place_MM), for comparison. See Seasons.cs.

          terrain s2rank <surface recipe.json> <bluemarble_500m folder> <sentinel2_squares folder> <out.csv> [--hyde folder]
              One line per land square: kind shares, flat share, Blue Marble's light and dark within
              each kind, 1940 land use and, where downloaded, Sentinel-2's, for ranking which squares
              to download (download_s2_squares.ps1).

          terrain s2detail <surface recipe.json> <sentinel2_squares folder> <out folder> [--threads N]
              The downloaded Sentinel-2 squares as finer light and dark within each kind (one
              grey CODE_r.tif per square and squares.csv), for a surface recipe's detailFineImages.

          terrain detailselect <map folder> <out folder> [--min-score 0.85] [--snow-source folder] [--scores file] [--threads N]
              Measure what the stored level 8 detail adds over the coarser fallback. Write the
              score and an editable tile list. With older bakes, --snow-source flags picks for
              another look if the source still contains likely snow or ice. Use --scores to try a
              different cutoff on the same bake without decoding its tiles again.

          terrain snow <snow folder> <surface recipe.json> <out folder> [--months 1,7] [--region w,s,e,n;...] [--forest map.png]
              Each month's snow on the ground (snow_MM.png) from NASA's monthly snow cover
              (download_snow_cover.ps1), gaps filled, and how much of it shows from above
              (snow_visibility.png, visibility.txt). All twelve months of the whole world unless
              told otherwise. See Snow.cs.

          terrain forestsnow <blue marble png> <snow folder> <surface recipe.json> <out folder> [--month 2]
              [--min-snow 0.95] [--min-tree 0.6]
              A test: how much of the ground's snow shows through the trees, measured from a winter
              Blue Marble picture (download_bluemarble_months.ps1). See ForestSnow.cs.

          terrain forestmap <out.png> <measured.png> [more measured.png...] [--radius-km 100] [--fallback 0.5]
              Join and smooth forestsnow's measured maps into one world map, for terrain snow --forest.

          terrain rugged <pack folder> <out.txt> [--squares 2000] [--min-lat -60]
              List the steepest 1 x 1 degree squares, the ones that deserve finer elevation data.
              Feed the list to download_copernicus90.ps1.

          terrain map <pack folder> <out.png>
              Draw a world map of the detail level stored at each place.

          terrain decisions <pack folder> <out.png>
              Draw, level by level, how much each tile changed the picture against the tile
              above it, divided by the limit, from the decisions.csv the bake left in the pack.

          terrain plan <pack folder> <recipe.json> [--map out.png] [--slope S] [--area KM2] [--stats file.csv]
              Predict the pack a recipe's detail settings would give, from an existing pack that
              was baked with looser settings. Takes seconds, where a bake takes half an hour.
              --slope and --area try other values without editing the recipe.
              --list LEVEL shows example tiles at that level, from least to most detail.
              --stats uses measurements saved from another pack (its detail_stats.csv), to
              try settings that keep more than the pack now in place.

          terrain selftest
              Check the tool's own reading and writing code.
        """;

    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 0)
        {
            Console.WriteLine(Usage);
            return 1;
        }

        try
        {
            var positional = args.Skip(1).Where(a => !a.StartsWith("--")).ToList();
            // --quick: zlib's normal effort instead of its smallest, for bakes that aren't released.
            if (args.Contains("--quick")) BakeSettings.Zlib = System.IO.Compression.CompressionLevel.Optimal;
            switch (args[0].ToLowerInvariant())
            {
                case "bake": return Bake(args, positional);
                case "authored":
                    if (positional.Count < 2) throw new ArgumentException("authored needs a surface recipe and a palette.");
                    return AuthoredPalette.Bake(SurfaceRecipe.Load(positional[0]), positional[1], Option(args, "--output"),
                        int.TryParse(Option(args, "--threads"), out int workers) ? workers : Math.Min(8, Environment.ProcessorCount));
                case "info": return Info(positional);
                case "height": return Height(positional);
                case "export": return Export(args, positional);
                case "coveredit":
                    if (positional.Count < 5) throw new ArgumentException("coveredit needs a surface recipe and a box: W S E N.");
                    return CoverEdit.Run(SurfaceRecipe.Load(positional[0]), Number(positional[1]), Number(positional[2]), Number(positional[3]), Number(positional[4]));
                case "seasons":
                    if (positional.Count < 2) throw new ArgumentException("seasons needs a surface recipe and an output folder.");
                    return Seasons.Run(SurfaceRecipe.Load(positional[0]), positional[1], Months(args),
                        Regions(args),
                        int.TryParse(Option(args, "--far-cells"), out int farCells) ? farCells : 2,
                        args.Contains("--place"),
                        int.TryParse(Option(args, "--threads"), out int seasonThreads) ? seasonThreads : Environment.ProcessorCount);
                case "s2rank":
                    if (positional.Count < 4) throw new ArgumentException("s2rank needs a surface recipe, the Blue Marble 500 m folder, the Sentinel-2 squares folder and an output CSV.");
                    return S2Rank.Run(SurfaceRecipe.Load(positional[0]), positional[1], positional[2], positional[3], Option(args, "--hyde"),
                        int.TryParse(Option(args, "--threads"), out int rankThreads) ? rankThreads : Environment.ProcessorCount);
                case "s2detail":
                    if (positional.Count < 3) throw new ArgumentException("s2detail needs a surface recipe, the Sentinel-2 squares folder and an output folder.");
                    return S2Detail.Run(SurfaceRecipe.Load(positional[0]), positional[1], positional[2],
                        int.TryParse(Option(args, "--threads"), out int detailThreads) ? detailThreads : Environment.ProcessorCount);
                case "s2mid":
                    if (positional.Count < 3) throw new ArgumentException("s2mid needs a surface recipe, the Sentinel-2 squares folder and an output folder.");
                    return S2Mid.Run(SurfaceRecipe.Load(positional[0]), positional[1], positional[2],
                        Option(args, "--region") is { } midBoxes ? midBoxes.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(b => Seasons.ParseBox(b)).ToList() : null,
                        int.TryParse(Option(args, "--radius"), out int midRadius) ? midRadius : 81,
                        int.TryParse(Option(args, "--threads"), out int midThreads) ? midThreads : 6, args.Contains("--across-kinds"));
                case "detailselect":
                    if (positional.Count < 2) throw new ArgumentException("detailselect needs a map folder and an output folder.");
                    return DetailSelect.Run(positional[0], positional[1],
                        Option(args, "--min-score") is { } minScore ? Number(minScore) : DetailSelect.DefaultMinimum,
                        Option(args, "--snow-source"), Option(args, "--scores"),
                        int.TryParse(Option(args, "--threads"), out int selectThreads) ? selectThreads : 6);
                case "snow":
                    if (positional.Count < 3) throw new ArgumentException("snow needs the snow folder, a surface recipe and an output folder.");
                    return Snow.Run(positional[0], SurfaceRecipe.Load(positional[1]), positional[2], Months(args), Regions(args),
                        int.TryParse(Option(args, "--threads"), out int snowThreads) ? snowThreads : Environment.ProcessorCount,
                        Option(args, "--forest"));
                case "forestsnow":
                    if (positional.Count < 4) throw new ArgumentException("forestsnow needs a Blue Marble picture, the snow folder, a surface recipe and an output folder.");
                    return ForestSnow.Run(positional[0], positional[1], SurfaceRecipe.Load(positional[2]), positional[3],
                        int.Parse(Option(args, "--month") ?? "2", CultureInfo.InvariantCulture),
                        double.Parse(Option(args, "--min-snow") ?? "0.95", CultureInfo.InvariantCulture),
                        double.Parse(Option(args, "--min-tree") ?? "0.6", CultureInfo.InvariantCulture),
                        int.TryParse(Option(args, "--threads"), out int forestThreads) ? forestThreads : Environment.ProcessorCount);
                case "forestmap":
                    if (positional.Count < 2) throw new ArgumentException("forestmap needs an output .png and at least one measured map from forestsnow.");
                    return ForestSnow.Combine(positional[0], positional.Skip(1).Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList(),
                        double.Parse(Option(args, "--radius-km") ?? "100", CultureInfo.InvariantCulture),
                        double.Parse(Option(args, "--fallback") ?? "0.5", CultureInfo.InvariantCulture));
                case "rugged":
                    if (positional.Count < 2) throw new ArgumentException("rugged needs a pack folder and an output file.");
                    return RuggedCells.Run(
                        positional[0], positional[1],
                        int.TryParse(Option(args, "--squares"), out int squares) ? squares : 2000,
                        double.TryParse(Option(args, "--min-lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out double minLat) ? minLat : -60.0,
                        int.TryParse(Option(args, "--level"), out int ruggedLevel) ? ruggedLevel : null);
                case "map":
                    if (positional.Count < 2) throw new ArgumentException("map needs a pack folder and an output .png.");
                    return DetailPlan.MapOfPack(positional[0], positional[1]);
                case "decisions":
                    if (Option(args, "--prune") is { } prune)
                    {
                        if (positional.Count < 1) throw new ArgumentException("decisions --prune needs a pack folder (a copy, not the game's pack).");
                        return DecisionMap.Prune(positional[0], Number(prune));
                    }

                    if (Option(args, "--what-if") is { } whatIf)
                    {
                        if (positional.Count < 1) throw new ArgumentException("decisions --what-if needs a pack folder (with decisions.csv).");
                        return DecisionMap.WhatIf(positional[0], whatIf.Split(',').Select(Number).ToArray());
                    }

                    if (positional.Count < 2) throw new ArgumentException("decisions needs a pack folder (with decisions.csv) and an output .png.");
                    return DecisionMap.Run(positional[0], positional[1]);
                case "bench":
                    if (positional.Count < 1) throw new ArgumentException("bench needs a terrain, cover or water pack folder.");
                    return CompressionBench(positional[0], int.TryParse(Option(args, "--count"), out int benchCount) ? benchCount : 400);
                case "plan": return Plan(args, positional);
                case "surface": return Surface(args, positional);
                case "timeless":
                    if (positional.Count < 1) throw new ArgumentException("timeless needs a timeless recipe.");
                    return Timeless.Run(positional[0], args.Contains("--retone"), args.Contains("--months"), args.Contains("--pattern"));
                case "colourpack":
                {
                    int listAt = Array.IndexOf(args, "--level8-tiles");
                    string level8Tiles = Option(args, "--level8-tiles");
                    if (listAt >= 0 && (string.IsNullOrWhiteSpace(level8Tiles) || level8Tiles.StartsWith("--", StringComparison.Ordinal)))
                        throw new ArgumentException("--level8-tiles needs the path to selected.csv.");
                    string[] folders = args.Where((arg, i) => i > 0 && i != listAt + 1 && !arg.StartsWith("--", StringComparison.Ordinal)).ToArray();
                    if (folders.Length < 3) throw new ArgumentException("colourpack needs a colour folder, a detail folder and an output folder.");
                    return ColourPack.Run(folders[0], folders[1], folders[2], folders.Length > 3 ? folders[3] : null, level8Tiles);
                }
                case "index":
                {
                    // terrain index <pack folder>...: write each pack's tiles.idx (PackIndex).
                    if (positional.Count < 1) throw new ArgumentException("index needs one or more pack folders.");
                    string[] kinds = { HeightTile.FileExtension, SurfaceTile.CoverExtension, SurfaceTile.ColourExtension, SurfaceTile.WaterExtension, SurfaceTile.DetailExtension, ColourPackTile.Extension };
                    foreach (string pack in positional)
                    {
                        string extension = kinds.FirstOrDefault(e => PackIndex.Scan(pack, e).Any())
                            ?? throw new InvalidDataException($"{pack} holds no tiles.");
                        Console.WriteLine($"{pack}: {PackIndex.Write(pack, extension)} {extension} tiles listed in {PackIndex.FileName}");
                        if (extension != ColourPackTile.Extension) continue;

                        // A colour pack also lists the tiles holding each half.
                        var tiles = PackIndex.Scan(pack, extension).Select(id => (id, flags: ColourPackTile.FlagsOf(Path.Combine(pack, id.PathWith(extension))))).ToList();
                        int colour = PackIndex.Write(pack, extension, tiles.Where(t => (t.flags & ColourPackTile.HasColour) != 0).Select(t => t.id).ToList(), ColourPackTile.ColourIndex);
                        int pattern = PackIndex.Write(pack, extension, tiles.Where(t => (t.flags & ColourPackTile.HasPattern) != 0).Select(t => t.id).ToList(), ColourPackTile.PatternIndex);
                        Console.WriteLine($"  {colour} with colour ({ColourPackTile.ColourIndex}), {pattern} with pattern ({ColourPackTile.PatternIndex})");
                    }

                    return 0;
                }
                case "covercompare":
                {
                    // terrain covercompare <a.tif> <b.tif>: how many land cover pixels differ, and how
                    // far they are from the file's edge (for checking terrain era --region).
                    if (positional.Count < 2) throw new ArgumentException("covercompare needs two land cover files of the same square.");
                    using TiffFile a = TiffFile.Open(positional[0]), b = TiffFile.Open(positional[1]);
                    var cacheA = new BlockCache(256L << 20);
                    var cacheB = new BlockCache(256L << 20);
                    var pa = new float[a.Width * a.Height];
                    var pb = new float[b.Width * b.Height];
                    a.ReadWindow(0, 0, a.Width, a.Height, pa, cacheA);
                    b.ReadWindow(0, 0, b.Width, b.Height, pb, cacheB);
                    double kmPerPixel = 3.0 * 111.195 / a.Width;
                    var bands = new long[6];
                    long differ = 0;
                    for (int i = 0; i < pa.Length; i++)
                    {
                        if (pa[i] == pb[i]) continue;
                        differ++;
                        int x = i % a.Width, y = i / a.Width;
                        double edgeKm = Math.Min(Math.Min(x, a.Width - 1 - x), Math.Min(y, a.Height - 1 - y)) * kmPerPixel;
                        bands[Math.Min((int)(edgeKm / 20), 5)]++;
                    }

                    Console.WriteLine($"{differ:#,0} of {pa.Length:#,0} pixels differ ({100.0 * differ / pa.Length:0.000}%)");
                    for (int band = 0; band < 6; band++) Console.WriteLine($"  {band * 20,3}{(band < 5 ? $"-{band * 20 + 20} km" : "+ km    ")} from the edge: {bands[band]:#,0}");
                    return 0;
                }
                case "forestpatches":
                {
                    // terrain forestpatches <worldcover folder> <edits folder> <out.csv>: blocks of a
                    // quarter degree that are still mostly fields in the edited copy but where fields
                    // or towns turned into trees: the round patches of forest that grow in old farmland
                    // when HYDE's share is a little under all of it. Sorted with the most first.
                    if (positional.Count < 3) throw new ArgumentException("forestpatches needs: <worldcover folder> <edits folder> <out.csv>.");
                    using var original = new LandCover(positional[0], 256L << 20);
                    using var edited = new LandCover(positional[0], 256L << 20, positional[1]);
                    int size = original.PixelsPerDegree * LandCover.FileSpanDeg, block = original.PixelsPerDegree / 4;
                    var names = Directory.EnumerateFiles(positional[1], "*.tif").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var patchSquares = new List<(int Column, int Row)>();
                    for (int row = 0; row < 60; row++)
                    {
                        for (int column = 0; column < 120; column++)
                        {
                            string name = edited.FileNameOf(column, row);
                            if (name != null && names.Contains(name)) patchSquares.Add((column, row));
                        }
                    }

                    var found = new System.Collections.Concurrent.ConcurrentBag<(double Km2, string Line)>();
                    System.Threading.Tasks.Parallel.ForEach(patchSquares, sq =>
                    {
                        var a = new byte[size * size];
                        var b = new byte[size * size];
                        long fx = (long)sq.Column * size, fy = 180L * original.PixelsPerDegree - (sq.Row + 1L) * size;
                        original.Read(fx, fy, size, size, a);
                        edited.Read(fx, fy, size, size, b);
                        for (int by = 0; by + block <= size; by += block)
                        {
                            for (int bx = 0; bx + block <= size; bx += block)
                            {
                                long land = 0, fields = 0, fieldsToTrees = 0, townsToTrees = 0;
                                for (int y = by; y < by + block; y++)
                                {
                                    for (int x = bx; x < bx + block; x++)
                                    {
                                        int i = y * size + x;
                                        if (b[i] != Cover.Water && b[i] < Cover.Count) land++;
                                        if (b[i] == Cover.Crop) fields++;
                                        if (b[i] == Cover.Tree && a[i] == Cover.Crop) fieldsToTrees++;
                                        if (b[i] == Cover.Tree && a[i] == Cover.Built) townsToTrees++;
                                    }
                                }

                                if (land == 0 || fields < 0.4 * land || fieldsToTrees + townsToTrees < 0.01 * land) continue;
                                double lat = 90 - (fy + by + block / 2.0) / original.PixelsPerDegree, lon = (fx + bx + block / 2.0) / original.PixelsPerDegree - 180;
                                double km2 = Math.Pow(111.195 / original.PixelsPerDegree, 2) * Math.Cos(lat * Math.PI / 180);
                                found.Add(((fieldsToTrees + townsToTrees) * km2, string.Join(",", Math.Round(lon, 3), Math.Round(lat, 3),
                                    Math.Round(fields * 100.0 / land), Math.Round(fieldsToTrees * km2, 1), Math.Round(townsToTrees * km2, 1))));
                            }
                        }
                    });
                    var sorted = found.OrderByDescending(f => f.Km2).ToList();
                    File.WriteAllLines(positional[2], new[] { "lon,lat,fields_percent,fields_to_trees_km2,towns_to_trees_km2" }.Concat(sorted.Select(f => f.Line)));
                    Console.WriteLine($"{sorted.Count} blocks written to {positional[2]}, {sorted.Sum(f => f.Km2):#,0} km² of new trees in them");
                    return 0;
                }
                case "erastats":
                {
                    // terrain erastats <worldcover folder> <edits folder> <out.csv>: for each edited
                    // land cover square, how much changed of each kind (km²), to pick places to check.
                    if (positional.Count < 3) throw new ArgumentException("erastats needs: <worldcover folder> <edits folder> <out.csv>.");
                    using var original = new LandCover(positional[0], 256L << 20);
                    using var edited = new LandCover(positional[0], 256L << 20, positional[1]);
                    int size = original.PixelsPerDegree * LandCover.FileSpanDeg;
                    var names = Directory.EnumerateFiles(positional[1], "*.tif").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
                    var edited2 = new List<(int Column, int Row)>();
                    for (int row = 0; row < 60; row++)
                    {
                        for (int column = 0; column < 120; column++)
                        {
                            string name = edited.FileNameOf(column, row);
                            if (name != null && names.Contains(name)) edited2.Add((column, row));
                        }
                    }

                    System.Threading.Tasks.Parallel.ForEach(edited2, sq =>
                    {
                        var a = new byte[size * size];
                        var b = new byte[size * size];
                        long fx = (long)sq.Column * size, fy = 180L * original.PixelsPerDegree - (sq.Row + 1L) * size;
                        original.Read(fx, fy, size, size, a);
                        edited.Read(fx, fy, size, size, b);
                        long town = 0, fields = 0, pasture = 0, toLand = 0, toWater = 0, other = 0;
                        for (int i = 0; i < a.Length; i++)
                        {
                            if (a[i] == b[i]) continue;
                            if (b[i] == Cover.Water) toWater++;
                            else if (a[i] == Cover.Water) toLand++;
                            else if (a[i] == Cover.Built) town++;
                            else if (a[i] == Cover.Crop) fields++;
                            else if (a[i] == Cover.Grass) pasture++;
                            else other++;
                        }

                        double lat = sq.Row * 3 - 90 + 1.5;
                        double km2 = Math.Pow(111.195 / original.PixelsPerDegree, 2) * Math.Cos(lat * Math.PI / 180);
                        lines.Add(string.Join(",", sq.Column * 3 - 180 + 1.5, lat, Math.Round(town * km2), Math.Round(fields * km2), Math.Round(pasture * km2),
                            Math.Round(toLand * km2), Math.Round(toWater * km2), Math.Round(other * km2)));
                    });
                    File.WriteAllLines(positional[2], new[] { "lon,lat,town_km2,fields_km2,pasture_km2,water_to_land_km2,land_to_water_km2,other_km2" }.Concat(lines.OrderBy(l => l)));
                    Console.WriteLine($"{lines.Count} squares written to {positional[2]}");
                    return 0;
                }
                case "covermap":
                    if (positional.Count < 4) throw new ArgumentException("covermap needs: <worldcover folder> <edits folder> <west,south,east,north> <out.png>.");
                    return EraEdits.CoverMap(positional[0], positional[1], positional[2].Split(",").Select(Number).ToArray(), positional[3]);
                case "seam":
                {
                    // terrain seam <surface recipe.json> <lon,lat;lon,lat> [--kind tree]: snaps a rough line to a seam (BandFix.Seam).
                    if (positional.Count < (Option(args, "--scan") != null ? 1 : 2)) throw new ArgumentException("seam needs: <surface recipe.json> <lon,lat;lon,lat>.");
                    int seamKind = Array.IndexOf(Cover.Names, (Option(args, "--kind") ?? "tree").ToLowerInvariant());
                    if (Option(args, "--scan") is { } scanBox) return BandFix.Scan(SurfaceRecipe.Load(positional[0]), scanBox.Split(',').Select(Number).ToArray(), (byte)seamKind, args.Contains("--patched"));
                    return BandFix.Seam(SurfaceRecipe.Load(positional[0]), BandFix.ParseOutline(positional[1]), (byte)seamKind, args.Contains("--patched"), args.Contains("--profile"), args.Contains("--trace"));
                }
                case "band":
                {
                    // terrain band <surface recipe.json> <name> <lon,lat;lon,lat;...> [--kind tree] [--share 1] [--seam <lon,lat;...>] [--line-width 0]:
                    // evens out a strip of the 500 m picture inside the outline, as a picture patch (BandFix).
                    if (positional.Count < 3) throw new ArgumentException("band needs: <surface recipe.json> <name> <lon,lat;lon,lat;...>.");
                    string kindName = Option(args, "--kind") ?? "tree";
                    int kindIndex = Array.IndexOf(Cover.Names, kindName.ToLowerInvariant());
                    if (kindIndex < 0) throw new ArgumentException($"Unknown kind \"{kindName}\".");
                    return BandFix.Run(SurfaceRecipe.Load(positional[0]), positional[1], BandFix.ParseOutline(positional[2]), (byte)kindIndex, Option(args, "--share") is { } share ? Number(share) : 1.0,
                        Option(args, "--seam") is { } seamLine ? BandFix.ParseOutline(seamLine) : null, Option(args, "--line-width") is { } lw ? Number(lw) : 0);
                }
                case "deblock":
                {
                    // terrain deblock <surface recipe.json> --scan <w,s,e,n> [--cell 0.5] [--min 2.0] [--csv out.csv] [--except <patch>]: finds the
                    // squares of JPEG compression in the 500 m picture; terrain deblock <surface recipe.json> <name> <w,s,e,n>:
                    // smooths them in a box, as a picture patch deblock_<name> (Deblock).
                    if (positional.Count < 1) throw new ArgumentException("deblock needs: <surface recipe.json> --scan <w,s,e,n>, or <surface recipe.json> <name> <w,s,e,n>.");
                    SurfaceRecipe dr = SurfaceRecipe.Load(positional[0]);
                    if (Option(args, "--phases") is { } phaseBox) return Deblock.Phases(dr, phaseBox.Split(',').Select(Number).ToArray());
                    if (Option(args, "--scan") is { } deblockBox)
                        return Deblock.Scan(dr, deblockBox.Split(',').Select(Number).ToArray(), Option(args, "--cell") is { } cell ? Number(cell) : 0.5,
                            Option(args, "--min") is { } min ? Number(min) : 2.0, Option(args, "--csv"), Option(args, "--except"));
                    if (positional.Count < 3) throw new ArgumentException("deblock needs: <surface recipe.json> <name> <w,s,e,n>.");
                    return Deblock.Run(dr, positional[1], positional[2].Split(',').Select(Number).ToArray());
                }
                case "picture":
                {
                    // terrain picture <surface recipe.json> <w,s,e,n> <out.png> [--sharp] [--contrast N]:
                    // a box of the raw colour picture (the 2 km one, or with --sharp the 500 m one),
                    // to see what is in the source rather than in the packs.
                    if (positional.Count < 3) throw new ArgumentException("picture needs: <surface recipe.json> <w,s,e,n> <out.png>.");
                    SurfaceRecipe pr = SurfaceRecipe.Load(positional[0]);
                    double[] box = positional[1].Split(',').Select(Number).ToArray();
                    // --images a.png;b.png;...: other 2 km pictures instead of the recipe's; with
                    // --median, each pixel takes the colour of the picture whose brightness there is
                    // the median of all of them (a whole colour from one picture, not mixed channels).
                    var paths = Option(args, "--images")?.Split(';') ?? new[] { pr.Resolve(pr.ColourImage) };
                    var pictures = paths.Select(p => { byte[] px = PngImage.ReadRgb(p, out int ww, out int hh); return (IWorldPicture)new ImagePicture(px, ww, hh); }).ToList();
                    IWorldPicture pic = pictures[0];
                    if (args.Contains("--median") && pictures.Count > 1) pic = new MedianPicture(pictures);
                    bool sharpWanted = args.Contains("--sharp");
                    IWorldPicture coarseOriginal = pic;
                    if (sharpWanted) pic = new TiledPicture(pr.Resolve(pr.DetailImages), pic, new BlockCache(1L << 30));
                    // --patched: with the recipe's picture patches laid over (PicturePatches).
                    if (args.Contains("--patched") && !string.IsNullOrWhiteSpace(pr.PictureEdits))
                    {
                        var fixes = PicturePatches.Load(pr.Resolve(pr.PictureEdits));
                        pic = sharpWanted ? new PatchedPicture(pic, fixes) : new PatchedPicture(pic, fixes, new TiledPicture(pr.Resolve(pr.DetailImages), coarseOriginal, new BlockCache(1L << 30)));
                    }

                    double contrast = Option(args, "--contrast") is { } ct ? Number(ct) : 1.0;
                    long x0 = (long)Math.Floor((box[0] + 180) * pic.PerDegree), x1 = (long)Math.Ceiling((box[2] + 180) * pic.PerDegree);
                    long y0 = (long)Math.Floor((90 - box[3]) * pic.PerDegree), y1 = (long)Math.Ceiling((90 - box[1]) * pic.PerDegree);
                    int cwid = (int)(x1 - x0), chei = (int)(y1 - y0);

                    // --export: the raw pixels as a patch to edit (PicturePatches), with its position file.
                    if (args.Contains("--export"))
                    {
                        var raw = new byte[(long)cwid * chei * 3];
                        for (long y = y0; y < y1; y++)
                        {
                            for (long x = x0; x < x1; x++)
                            {
                                if (!pic.TryGet(x, y, out byte r, out byte g, out byte b)) continue;
                                long i = ((y - y0) * cwid + (x - x0)) * 3;
                                raw[i] = r; raw[i + 1] = g; raw[i + 2] = b;
                            }
                        }

                        string full = Path.GetFullPath(positional[2]);
                        PicturePatches.Save(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full), sharpWanted ? "500m" : "2km", x0, y0, cwid, chei, raw, null);
                        Console.WriteLine($"{cwid} x {chei} pixels exported to {full}, with its position in {Path.ChangeExtension(full, ".json")}");
                        return 0;
                    }

                    // --highpass KM: only the light and dark against the average over about KM km,
                    // as grey, to find seams and other straight edges. With --forest, only forest
                    // counts, smoothed over about 4 km, so the strips between satellite passes stand
                    // out from the fields and rivers (other ground is mid grey).
                    if (Option(args, "--highpass") is { } hp)
                    {
                        double pxKm = 111.195 / pic.PerDegree;
                        int radius = Math.Max(1, (int)Math.Round(Number(hp) / pxKm / 3));
                        bool forestOnly = args.Contains("--forest");
                        using LandCover hpCover = forestOnly ? new LandCover(pr.Resolve(pr.LandCover), 1L << 30) : null;
                        double coverRatio = forestOnly ? hpCover.PixelsPerDegree / pic.PerDegree : 0;
                        var kindBuffer = new byte[1];
                        var light = new float[cwid * chei];
                        var weight = new float[cwid * chei];
                        for (long y = y0; y < y1; y++)
                        {
                            for (long x = x0; x < x1; x++)
                            {
                                if (!pic.TryGet(x, y, out byte r, out byte g, out byte b)) continue;
                                if (forestOnly)
                                {
                                    hpCover.Read((long)Math.Floor((x + 0.5) * coverRatio), (long)Math.Floor((y + 0.5) * coverRatio), 1, 1, kindBuffer);
                                    if (kindBuffer[0] != Cover.Tree) continue;
                                }

                                long i = (y - y0) * cwid + (x - x0);
                                light[i] = MathF.Log(1 + r * 0.3f + g * 0.6f + b * 0.1f);
                                weight[i] = 1;
                            }
                        }

                        float[] Smooth(float[] values, int rad)
                        {
                            var v = (float[])values.Clone();
                            var w = (float[])weight.Clone();
                            for (int i = 0; i < v.Length; i++) v[i] *= w[i];
                            for (int pass = 0; pass < 3; pass++) { Filters.BoxBlur(v, cwid, chei, rad); Filters.BoxBlur(w, cwid, chei, rad); }
                            for (int i = 0; i < v.Length; i++) v[i] = w[i] > 0.05f ? v[i] / w[i] : float.NaN;
                            return v;
                        }

                        float[] fine = forestOnly ? Smooth(light, Math.Max(1, (int)Math.Round(4 / pxKm / 3))) : light;
                        float[] smooth = Smooth(light, radius);
                        var grey = new Canvas(cwid, chei, (128, 128, 128));
                        for (int i = 0; i < light.Length; i++)
                        {
                            if (float.IsNaN(fine[i]) || float.IsNaN(smooth[i])) continue;
                            byte v = (byte)Math.Clamp(128 + (fine[i] - smooth[i]) * 255 * contrast, 0, 255);
                            grey.Set(i % cwid, i / cwid, (v, v, v));
                        }

                        grey.SavePng(positional[2]);
                        Console.WriteLine($"{cwid} x {chei} pixels of light and dark written to {positional[2]}");
                        return 0;
                    }
                    double mean = 0; long count = 0;
                    for (long y = y0; y < y1; y += 4) for (long x = x0; x < x1; x += 4) if (pic.TryGet(x, y, out _, out byte gg, out _)) { mean += gg; count++; }
                    mean /= Math.Max(count, 1);
                    var canvas = new Canvas(cwid, chei, (0, 0, 0));
                    byte Stretch(byte v) => (byte)Math.Clamp(mean + (v - mean) * contrast, 0, 255);
                    for (long y = y0; y < y1; y++)
                    {
                        for (long x = x0; x < x1; x++)
                        {
                            if (!pic.TryGet(x, y, out byte r, out byte g, out byte b)) continue;
                            canvas.Set((int)(x - x0), (int)(y - y0), (Stretch(r), Stretch(g), Stretch(b)));
                        }
                    }

                    canvas.SavePng(positional[2]);
                    Console.WriteLine($"{cwid} x {chei} pixels written to {positional[2]}");
                    return 0;
                }
                case "eramap":
                    if (positional.Count < 3) throw new ArgumentException("eramap needs: <worldcover folder> <edits folder> <out.png>.");
                    return EraEdits.ChangeMap(positional[0], positional[1], positional[2]);
                case "era":
                    if (positional.Count < 1) throw new ArgumentException("era needs an era recipe file.");
                    if (args.Contains("--changed") || args.Contains("--record")) return EraEdits.RunChanged(EraRecipe.Load(positional[0]), args.Contains("--record"));
                    return EraEdits.Run(EraRecipe.Load(positional[0]), towns: !args.Contains("--no-towns"), farmland: !args.Contains("--no-farmland"),
                        region: Option(args, "--region")?.Split(';').Select(box => box.Split(',').Select(Number).ToArray()).ToArray(), from: Option(args, "--from"));
                case "bland": return Bland(args, positional);
                case "compare":
                    if (Option(args, "--tile") is { } tilePath) return CompareTile(positional, tilePath);
                    return Compare(positional);
                case "blandmap": return BlandMapCommand(args, positional);
                case "groundtex": return GroundTexturesCommand(args, positional);
                case "samplepick":
                {
                    // terrain samplepick <worldcover folder> <sites.csv> <out.csv> [--size-km 88]
                    // [--max-water 0.0015] [--max-built 0.05] (SamplePick.cs)
                    if (positional.Count < 3) throw new ArgumentException("samplepick needs: <worldcover folder> <sites.csv> <out.csv>.");
                    using var cover = new LandCover(positional[0], 512L << 20);
                    var picks = SamplePick.Run(cover, SamplePick.ReadSites(positional[1]),
                        Option(args, "--size-km") is { } km ? Number(km) : 88,
                        Option(args, "--max-water") is { } w ? Number(w) : 0.0015,
                        Option(args, "--max-built") is { } b ? Number(b) : 0.05);
                    SamplePick.Save(positional[2], picks);
                    return 0;
                }
                case "preview":
                    if (positional.Count < 6) throw new ArgumentException("preview needs: <data folder> <out.png> <west> <south> <east> <north>.");
                    if (args.Contains("--blocky")) SurfacePreview.Smooth = false;
                    if (args.Contains("--clamp-edges")) SurfacePreview.ClampEdges = true;
                    if (Option(args, "--softness") is { } softness) SurfacePreview.Softness = Number(softness);
                    if (Option(args, "--sharpness") is { } sharpness) SurfacePreview.Sharpness = Number(sharpness);
                    return SurfacePreview.Run(positional[0], positional[1],
                        Number(positional[2]), Number(positional[3]), Number(positional[4]), Number(positional[5]),
                        int.TryParse(Option(args, "--width"), out int previewWidth) ? previewWidth : 1600,
                        Option(args, "--relief") is { } relief ? Number(relief) : 0.5,
                        Option(args, "--heights"));
                case "selftest": return SelfTest.Run();
                default:
                    Console.WriteLine(Usage);
                    return 1;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or FormatException or ArgumentException)
        {
            Console.Error.WriteLine($"Error: {e.Message}");
            return 2;
        }
    }

    /// <summary>--months 1,7, or all twelve.</summary>
    private static int[] Months(string[] args) =>
        Option(args, "--months") is { } months ? months.Split(',').Select(int.Parse).ToArray() : Enumerable.Range(1, 12).ToArray();

    /// <summary>--region w,s,e,n[;w,s,e,n...], or the whole world.</summary>
    private static List<(double W, double S, double E, double N)> Regions(string[] args) =>
        Option(args, "--region") is { } boxes ? boxes.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(b => Seasons.ParseBox(b)).ToList() : Seasons.World;

    private static string Option(string[] args, string name)
    {
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private static int Bake(string[] args, List<string> positional)
    {
        if (positional.Count < 1) throw new ArgumentException("bake needs a recipe file.");
        // An option's value is not a positional argument.
        Recipe recipe = Recipe.Load(positional[0]);
        if (Option(args, "--output") is { } elsewhere) recipe.Output = Path.GetFullPath(elsewhere);
        string output = recipe.Resolve(recipe.Output);
        bool clean = args.Contains("--clean");
        int threads = int.TryParse(Option(args, "--threads"), out int t) ? t : Math.Max(1, Environment.ProcessorCount - 2);

        // --changed: an update over whatever the sources changed since the last bake (the 1946
        // valleys, usually); --record: write down the sources as they are.
        string manifestPath = Path.Combine(output, InputManifest.FileName);
        string updateText = Option(args, "--update");
        bool changedRun = args.Contains("--changed");
        InputManifest manifest = null;
        if (changedRun || args.Contains("--record") || (updateText == null && recipe.OnlyBounds == null))
        {
            var checkTimer = Stopwatch.StartNew();
            InputManifest before = InputManifest.Load(manifestPath);
            manifest = InputManifest.ForHeights(recipe, before);
            if (args.Contains("--record"))
            {
                manifest.Save(manifestPath);
                Console.WriteLine($"Wrote down the {manifest.Count} sources as they are in {manifestPath}, in {checkTimer.Elapsed.TotalSeconds:0.0} s.");
                return 0;
            }

            if (changedRun)
            {
                if (updateText != null || clean) throw new ArgumentException("--changed finds its own boxes; leave out --update and --clean.");
                if (before == null)
                {
                    throw new InvalidDataException($"--changed compares with the sources of the last bake, written down in {manifestPath}, and there are none. " +
                        "Bake in full once, or add --record instead if the pack already matches the sources.");
                }

                var (changed, global) = manifest.Changes(before);
                Console.WriteLine($"  checked {manifest.Count} sources in {checkTimer.Elapsed.TotalSeconds:0.0} s");
                if (global.Count > 0)
                {
                    Console.WriteLine("  these sources apply everywhere and changed, so only a full bake will do (terrain bake ... --clean):");
                    foreach (string g in global) Console.WriteLine($"    {g}");
                    return 1;
                }

                if (changed.Count == 0)
                {
                    Console.WriteLine("Heights: nothing changed since the last bake.");
                    return 0;
                }

                double[][] boxes = InputManifest.Merge(changed, 0.05);
                Console.WriteLine($"  {changed.Count} sources changed: updating {boxes.Length} boxes, {InputManifest.WorldShare(boxes):0.0%} of the world");
                updateText = InputManifest.Describe(boxes);
            }
        }

        // --update w,s,e,n[;w,s,e,n...]: rebake only those boxes into the existing pack.
        double[][] update = updateText?.Split(';').Select(box => box.Split(',').Select(Number).ToArray()).ToArray();
        if (update != null)
        {
            if (update.Any(box => box.Length != 4 || box[0] >= box[2] || box[1] >= box[3]))
            {
                throw new ArgumentException("--update needs west,south,east,north, or several boxes separated by semicolons.");
            }

            if (clean) throw new ArgumentException("Use --update or --clean, not both.");
            if (recipe.OnlyBounds != null) throw new ArgumentException("--update can't be used with a recipe's onlyBounds.");
            update = PackUpdate.Snap(update);
            Console.WriteLine("  update: rebaking " + string.Join("; ", update.Select(b => $"{b[0]:0.###},{b[1]:0.###},{b[2]:0.###},{b[3]:0.###}")) +
                              $" (widened to whole level {PackUpdate.SnapLevel} tiles) into the existing pack");
        }
        else if (Directory.Exists(output))
        {
            var levelFolders = Directory.EnumerateDirectories(output)
                .Where(folder => int.TryParse(Path.GetFileName(folder), out _)).ToList();
            if (levelFolders.Count > 0 && !clean)
            {
                throw new IOException(
                    $"{output} already holds terrain tiles. Add --clean to replace them, or bake to another folder.");
            }

            foreach (string folder in levelFolders) Directory.Delete(folder, recursive: true);
            File.Delete(Path.Combine(output, "detail_stats.csv"));
        }

        // Decoded source blocks kept in memory. Elevation files are read in a scattered order,
        // so a generous cache saves a great deal of repeated decompression.
        var cache = new BlockCache(2L << 30);
        var layers = new List<IElevationSource>();
        foreach (SourceSettings settings in recipe.Sources)
        {
            IElevationSource layer;
            if (!string.IsNullOrEmpty(settings.Pack))
            {
                layer = new PackElevationSource(recipe.Resolve(settings.Pack));
            }
            else
            {
                string path = recipe.Resolve(settings.Path ?? throw new InvalidDataException("A source needs a \"path\" or a \"pack\"."));
                if (Directory.Exists(path)) layer = new TiffFolderSource(path, cache, settings);
                else if (File.Exists(path)) layer = new TiffElevationSource(path, cache, settings);
                else throw new IOException($"Source not found: {path}");
            }

            if (!string.IsNullOrWhiteSpace(settings.Squares))
            {
                layer = new SquareLimitedSource(layer, SquareLimitedSource.ReadSquares(recipe.Resolve(settings.Squares)));
            }

            if (settings.FeatherKm > 0)
            {
                // The squares it covers: its files', and only those on its list if it has one.
                var featherFolder = (layer as SquareLimitedSource)?.Inner as TiffFolderSource ?? layer as TiffFolderSource
                             ?? throw new InvalidDataException("featherKm needs a source that is a folder of 1 x 1 degree files.");
                HashSet<(int Lat, int Lon)> covered = featherFolder.Squares();
                if (layer is SquareLimitedSource limited) covered.IntersectWith(limited.SquareSet);
                layer = new FeatheredSource(layer, covered, settings.FeatherKm);
            }

            string files = layer is TiffFolderSource folder ? $", {folder.FileCount} files" : "";
            Console.WriteLine($"  source: {layer.Name}{files}, lon {layer.West:0.##}..{layer.East:0.##}, " +
                              $"lat {layer.South:0.##}..{layer.North:0.##}, detail to level {layer.NativeLevel}");
            layers.Add(layer);
        }

        new Baker(recipe, new LayeredSource(layers), update).Run(threads);
        foreach (IElevationSource layer in layers) (layer as IDisposable)?.Dispose();
        if (manifest != null) manifest.Save(manifestPath);
        return 0;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>terrain groundtex: the close-up ground textures, from satellite samples (GroundTextures.cs).</summary>
    private static int GroundTexturesCommand(string[] args, List<string> positional)
    {
        if (positional.Count < 2) throw new ArgumentException("groundtex needs: <samples folder of PNGs> <out folder>.");
        var settings = new GroundTextures.Settings
        {
            BlurM = Option(args, "--blur-m") is { } b ? Number(b) : 500,
            PixelM = Option(args, "--pixel-m") is { } p ? Number(p) : 43,
            Chroma = Option(args, "--chroma") is { } c ? Number(c) : 0.5,
            Soften = Option(args, "--soften") is { } so ? Number(so) : 2.5,
        };
        // --pick tree=tree_congo,bare=bare_dunes: which sample each kind uses (default: the first).
        var pick = (Option(args, "--pick") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Split('=')).ToDictionary(s => s[0], s => s[1]);
        GroundTextures.Run(positional[0], positional[1], settings, pick);
        // --all <folder>: also every sample, named after it, for the regional versions.
        // --blur-for bare_sand_sea=2000: a larger blur for named samples, to keep a coarser pattern.
        var blurFor = (Option(args, "--blur-for") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Split('=')).ToDictionary(s => s[0], s => Number(s[1]));
        if (Option(args, "--all") is { } all) GroundTextures.RunAll(positional[0], all, settings, blurFor);
        return 0;
    }

    private static int BlandMapCommand(string[] args, List<string> positional)
    {
        if (positional.Count < 2) throw new ArgumentException("blandmap needs: <survey.csv> <out.png>.");
        var cells = BlandSurvey.Load(positional[0]);
        var settings = new BlandMap.Settings
        {
            Bland = Option(args, "--bland") is { } b ? Number(b) : 0.7,
            DuneRippleM = Option(args, "--dune") is { } d ? Number(d) : 1.5,
            ColourGain = Option(args, "--gain") is { } g ? Number(g) : 0.2,
            MinPatches = Option(args, "--min-patches") is { } mp ? int.Parse(mp, CultureInfo.InvariantCulture) : 0,
        };
        double[][] boxes = Option(args, "--measured")?.Split(';').Select(box => box.Split(',').Select(Number).ToArray()).ToArray() ?? Array.Empty<double[]>();
        BlandMap.Draw(positional[1], cells, settings, boxes, Option(args, "--title") ?? "Where the ground looks bland up close, and what would fix it");
        foreach (var group in cells.GroupBy(c => BlandMap.Classify(c, settings)).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {group.Key,-12} {group.Count(),6} squares   " +
                string.Join(", ", group.GroupBy(c => Cover.Names[c.Kind]).OrderByDescending(k => k.Count()).Take(4).Select(k => $"{k.Key} {k.Count()}")));
        }

        // --list <out.csv>: the squares the sharper picture fixes (Colour or Both), for detailFineSquares.
        if (Option(args, "--list") is { } list)
        {
            var fixedByColour = cells.Where(c => BlandMap.Classify(c, settings) is BlandMap.Fix.Colour or BlandMap.Fix.Both).ToList();
            File.WriteAllLines(list, new[] { $"# Bland squares the 500 m picture makes less smooth (terrain blandmap {Path.GetFileName(positional[0])} --list)." }
                .Concat(fixedByColour.Select(c => $"{c.Lat},{c.Lon}")));
            Console.WriteLine($"  wrote {fixedByColour.Count} squares to {list}");
        }

        return 0;
    }

    /// <summary>terrain compare: how two height packs differ, tile by tile.</summary>
    /// <summary>
    /// terrain compare <pack> <pack> --tile level/x/y: where the heights of one tile differ, and
    /// the place of the biggest difference.
    /// </summary>
    private static int CompareTile(List<string> positional, string tilePath)
    {
        if (positional.Count < 2) throw new ArgumentException("compare --tile needs two pack folders.");
        string file = tilePath.Replace('\\', '/').TrimEnd('/') + HeightTile.FileExtension;
        float[] x = HeightTile.Decode(File.ReadAllBytes(Path.Combine(positional[0], file))).Heights;
        float[] y = HeightTile.Decode(File.ReadAllBytes(Path.Combine(positional[1], file))).Heights;
        string[] parts = tilePath.Split('/', '\\');
        var id = new TileId(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
        const int n = HeightTile.Samples;
        double step = id.SizeDeg / HeightTile.Intervals;
        int over50 = 0, worstAt = 0;
        double worst = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double d = Math.Abs(x[i] - y[i]);
            if (d > 50) over50++;
            if (d > worst) { worst = d; worstAt = i; }
        }

        int row = worstAt / n, column = worstAt % n;
        Console.WriteLine($"{over50} samples differ by more than 50 m; the most, {worst:0} m ({x[worstAt]:0} -> {y[worstAt]:0}), " +
                          $"at {id.West + column * step:0.0000} E, {id.South + row * step:0.0000} N (row {row}, column {column})");
        for (int r = Math.Min(row + 2, n - 1); r >= Math.Max(row - 2, 0); r--)
        {
            for (int c = Math.Max(column - 3, 0); c <= Math.Min(column + 3, n - 1); c++) Console.Write($"{x[r * n + c],6:0}/{y[r * n + c],-6:0}");
            Console.WriteLine();
        }

        return 0;
    }

    private static int Compare(List<string> positional)
    {
        if (positional.Count < 2) throw new ArgumentException("compare needs two pack folders.");
        string surfaceExtension = new[] { SurfaceTile.ColourExtension, SurfaceTile.WaterExtension, SurfaceTile.CoverExtension, SurfaceTile.DetailExtension }
            .FirstOrDefault(e => Directory.EnumerateFiles(positional[0], "*" + e, SearchOption.AllDirectories).Any());
        if (surfaceExtension != null) return CompareSurface(positional[0], positional[1], surfaceExtension);
        var a = new TerrainPackSet();
        var b = new TerrainPackSet();
        a.AddPack(positional[0]);
        b.AddPack(positional[1]);
        var both = a.AllTiles.Where(b.Has).ToList();
        int onlyA = a.TileCount - both.Count, onlyB = b.TileCount - both.Count;
        double worst = 0, sum = 0;
        long samples = 0, differing = 0;
        TileId worstTile = default;
        object gate = new();
        System.Threading.Tasks.Parallel.ForEach(both, id =>
        {
            float[] x = a.Load(id).Heights, y = b.Load(id).Heights;
            double tileWorst = 0, tileSum = 0;
            long tileDiffering = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double d = Math.Abs(x[i] - y[i]);
                tileSum += d;
                if (d > 0) tileDiffering++;
                if (d > tileWorst) tileWorst = d;
            }

            lock (gate)
            {
                sum += tileSum;
                samples += x.Length;
                differing += tileDiffering;
                if (tileWorst > worst) { worst = tileWorst; worstTile = id; }
            }
        });
        Console.WriteLine($"{both.Count:#,0} tiles in both, {onlyA:#,0} only in the first, {onlyB:#,0} only in the second");
        Console.WriteLine($"heights: {100.0 * differing / Math.Max(samples, 1):0.00}% of samples differ, by {sum / Math.Max(samples, 1):0.000} m on average, at most {worst:0.0} m (tile {worstTile})");
        return 0;
    }

    /// <summary>
    /// terrain bench: re-compresses a sample of a pack's tiles at each zlib effort and reports
    /// the time and size of each, to choose the effort the bakes use.
    /// </summary>
    private static int CompressionBench(string pack, int count)
    {
        string[] files = new[] { HeightTile.FileExtension, SurfaceTile.CoverExtension, SurfaceTile.WaterExtension }
            .SelectMany(e => Directory.EnumerateFiles(pack, "*" + e, SearchOption.AllDirectories)).ToArray();
        if (files.Length == 0) throw new IOException($"No height, cover or water tiles in {pack}.");
        var random = new Random(1);
        string[] sample = files.OrderBy(_ => random.Next()).Take(count).ToArray();
        var levels = new[] { System.IO.Compression.CompressionLevel.SmallestSize, System.IO.Compression.CompressionLevel.Optimal, System.IO.Compression.CompressionLevel.Fastest };
        Console.WriteLine($"{sample.Length} tiles from {pack}: bytes on disk today {sample.Sum(f => new FileInfo(f).Length) / 1e6:0.00} MB");
        foreach (var level in levels)
        {
            long bytes = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (string file in sample)
            {
                byte[] data = File.ReadAllBytes(file);
                if (file.EndsWith(HeightTile.FileExtension))
                {
                    HeightTile tile = HeightTile.Decode(data);
                    bytes += tile.Encode(BitConverter.ToSingle(data, 8), level).Length;
                }
                else
                {
                    SurfaceTile tile = SurfaceTile.Decode(data);
                    bytes += tile.Encode(null, (data[5] & 4) == 0, level).Length;
                }
            }

            double ms = timer.Elapsed.TotalMilliseconds;
            Console.WriteLine($"  {level,-12} {ms / sample.Length,7:0.0} ms a tile  {bytes / 1e6,7:0.00} MB");
        }

        return 0;
    }

    /// <summary>
    /// terrain compare on two cover, colour, water or detail packs: which tiles only one holds, and
    /// for the rest how far their samples differ (0-255 per channel), level by level.
    /// </summary>
    private static int CompareSurface(string first, string second, string extension)
    {
        static Dictionary<string, string> Files(string pack, string extension) =>
            Directory.EnumerateFiles(pack, "*" + extension, SearchOption.AllDirectories)
                .ToDictionary(f => Path.GetRelativePath(pack, f).Replace('\\', '/'), f => f);

        var a = Files(first, extension);
        var b = Files(second, extension);
        string waterBeside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(first).TrimEnd('/', '\\'))!, "water");
        var both = a.Keys.Where(b.ContainsKey).ToList();
        var levels = new SortedDictionary<int, (long Both, long OnlyA, long OnlyB, long Same, long Samples, long Over4, double Worst)>();
        void Add(string key, Func<(long, long, long, long, long, long, double), (long, long, long, long, long, long, double)> change)
        {
            int level = int.Parse(key.Split('/')[0]);
            lock (levels)
            {
                levels.TryGetValue(level, out var v);
                levels[level] = change(v);
            }
        }

        foreach (string key in a.Keys.Where(k => !b.ContainsKey(k))) Add(key, v => (v.Item1, v.Item2 + 1, v.Item3, v.Item4, v.Item5, v.Item6, v.Item7));
        foreach (string key in b.Keys.Where(k => !a.ContainsKey(k))) Add(key, v => (v.Item1, v.Item2, v.Item3 + 1, v.Item4, v.Item5, v.Item6, v.Item7));
        System.Threading.Tasks.Parallel.ForEach(both, key =>
        {
            byte[] fa = File.ReadAllBytes(a[key]), fb = File.ReadAllBytes(b[key]);
            if (fa.AsSpan().SequenceEqual(fb))
            {
                Add(key, v => (v.Item1 + 1, v.Item2, v.Item3, v.Item4 + 1, v.Item5, v.Item6, v.Item7));
                return;
            }

            SurfaceTile x = SurfaceTile.Decode(fa, f => Jpeg.Decode(f, out _, out _)), y = SurfaceTile.Decode(fb, f => Jpeg.Decode(f, out _, out _));
            long over = 0;
            int worst = 0, worstAt = 0;
            // Colour tiles: the sea tone (4th channel) only shows where there is water, so it is
            // left out of the comparison; compare the water packs for the coasts.
            int compared = extension == SurfaceTile.ColourExtension ? 3 * SurfaceTile.SampleCount : x.Data.Length;
            // Land colour only shows on land: with a water pack beside the first colour pack, each
            // difference counts in proportion to the land share there.
            float[] land = null;
            if (extension == SurfaceTile.ColourExtension && Directory.Exists(waterBeside))
            {
                string[] parts = key.Split('/');
                var id = new TileId(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(Path.GetFileNameWithoutExtension(parts[2])));
                land = PackUpdate.Read(waterBeside, id, SurfaceTile.WaterExtension, out _)?[0].Select(w => 1f - w / 255f).ToArray();
            }

            for (int i = 0; i < compared; i++)
            {
                int d = Math.Abs(x.Data[i] - y.Data[i]);
                if (land != null) d = (int)MathF.Round(d * land[i % SurfaceTile.SampleCount]);
                if (d > 4) over++;
                if (d > worst) { worst = d; worstAt = i; }
            }

            if (Environment.GetEnvironmentVariable("TNS_COMPARE_VERBOSE") == "1")
            {
                int channel = worstAt / SurfaceTile.SampleCount, sample = worstAt % SurfaceTile.SampleCount;
                Console.WriteLine($"    {key}: worst {worst} in channel {channel} at row {sample / SurfaceTile.Samples}, column {sample % SurfaceTile.Samples} " +
                                  $"({x.Data[worstAt]} vs {y.Data[worstAt]}), {over} values off by >4");
            }

            Add(key, v => (v.Item1 + 1, v.Item2, v.Item3, v.Item4, v.Item5 + compared, v.Item6 + over, Math.Max(v.Item7, worst)));
        });

        Console.WriteLine($"{extension} tiles: {both.Count:#,0} in both, {a.Count - both.Count:#,0} only in the first, {b.Count - both.Count:#,0} only in the second");
        Console.WriteLine("  level     both   only 1st  only 2nd  identical  values off by >4   worst");
        foreach (var (level, v) in levels)
        {
            Console.WriteLine($"  {level,5} {v.Both,8} {v.OnlyA,10} {v.OnlyB,9} {v.Same,10} {100.0 * v.Over4 / Math.Max(v.Samples, 1),15:0.000}% {v.Worst,7}");
        }

        return 0;
    }

    private static int Bland(string[] args, List<string> positional)
    {
        if (positional.Count < 3) throw new ArgumentException("bland needs: <surface recipe> <data folder> <out.csv>.");
        SurfaceRecipe recipe = SurfaceRecipe.Load(positional[0]);
        if (Option(args, "--sharp") is { } sharp) recipe.DetailImages = Path.GetFullPath(sharp);
        int threads = Math.Max(1, Environment.ProcessorCount - 2);
        // --patches 3: a 3 x 3 grid of patches per square instead of one at the centre.
        // --detail-level 6: judge the map with detail no deeper than level 6, as it looks without the sharper picture.
        int patches = Option(args, "--patches") is { } p ? int.Parse(p, CultureInfo.InvariantCulture) : 1;
        int detailLevel = Option(args, "--detail-level") is { } d ? int.Parse(d, CultureInfo.InvariantCulture) : 9;
        Console.WriteLine($"  {patches} x {patches} patches a square, detail to level {detailLevel}");
        var cells = BlandSurvey.Measure(recipe, positional[1], threads, patches, detailLevel);
        BlandSurvey.Save(positional[2], cells);
        Console.WriteLine($"Wrote {positional[2]}: {cells.Count} squares of land");
        return 0;
    }

    private static int Surface(string[] args, List<string> positional)
    {
        if (positional.Count < 1) throw new ArgumentException("surface needs a surface recipe file.");
        SurfaceRecipe recipe = SurfaceRecipe.Load(positional[0]);
        int threads = int.TryParse(Option(args, "--threads"), out int t) ? t : Math.Max(1, Environment.ProcessorCount - 2);
        // One box, or several separated by semicolons: w,s,e,n;w,s,e,n
        string updateBoxes = Option(args, "--update");
        if (updateBoxes != null && Option(args, "--region") != null) throw new ArgumentException("Use --region or --update, not both.");

        // --changed: an update over whatever the inputs changed since the last bake (InputManifest);
        // --record: write down the inputs as they are, for packs that already match them.
        string manifestPath = Path.Combine(recipe.Resolve(recipe.CoverOutput), InputManifest.FileName);
        InputManifest manifest = null;
        bool changedRun = args.Contains("--changed");
        if (changedRun || args.Contains("--record") || (updateBoxes == null && Option(args, "--region") == null && !args.Contains("--detail-only")))
        {
            var timer = Stopwatch.StartNew();
            InputManifest before = InputManifest.Load(manifestPath);
            manifest = InputManifest.ForSurface(recipe, before);
            if (args.Contains("--record"))
            {
                manifest.Save(manifestPath);
                Console.WriteLine($"Wrote down the {manifest.Count} inputs as they are in {manifestPath}, in {timer.Elapsed.TotalSeconds:0.0} s.");
                return 0;
            }

            if (changedRun)
            {
                if (updateBoxes != null || Option(args, "--region") != null) throw new ArgumentException("--changed finds its own boxes; leave out --update and --region.");
                if (before == null)
                {
                    throw new InvalidDataException($"--changed compares with the inputs of the last bake, written down in {manifestPath}, and there are none. " +
                        "Bake in full once, or add --record instead if the packs already match the inputs.");
                }

                var (changed, global) = manifest.Changes(before);
                Console.WriteLine($"  checked {manifest.Count} inputs in {timer.Elapsed.TotalSeconds:0.0} s");
                if (global.Count > 0)
                {
                    Console.WriteLine("  these inputs apply everywhere and changed, so only a full bake will do (terrain surface ... --clean):");
                    foreach (string g in global) Console.WriteLine($"    {g}");
                    return 1;
                }

                if (changed.Count == 0)
                {
                    Console.WriteLine("Surface: nothing changed since the last bake.");
                    return 0;
                }

                // The colour detail of a changed place is averaged from the land up to about half a
                // degree round it, so the boxes reach that far.
                double[][] boxes = InputManifest.Merge(changed, 0.6);
                Console.WriteLine($"  {changed.Count} inputs changed: updating {boxes.Length} boxes, {InputManifest.WorldShare(boxes):0.0%} of the world");
                updateBoxes = InputManifest.Describe(boxes);
            }
        }

        double[][] region = (updateBoxes ?? Option(args, "--region"))?.Split(';').Select(box => box.Split(',').Select(Number).ToArray()).ToArray();
        if (region != null && region.Any(box => box.Length != 4 || box[0] >= box[2] || box[1] >= box[3]))
        {
            throw new ArgumentException("--region and --update need west,south,east,north, or several boxes separated by semicolons.");
        }

        bool update = updateBoxes != null;
        if (update)
        {
            region = PackUpdate.Snap(region);
            Console.WriteLine("  update: rebaking " + string.Join("; ", region.Select(b => $"{b[0]:0.###},{b[1]:0.###},{b[2]:0.###},{b[3]:0.###}")) +
                              $" (widened to whole level {PackUpdate.SnapLevel} tiles) into the existing packs");
        }

        bool detailOnly = args.Contains("--detail-only");
        var outputs = detailOnly
            ? new[] { recipe.Resolve(recipe.DetailOutput) }
            : new[] { recipe.Resolve(recipe.CoverOutput), recipe.Resolve(recipe.ColourOutput), recipe.Resolve(recipe.WaterOutput), recipe.Resolve(recipe.DetailOutput) };
        foreach (string output in outputs)
        {
            if (update)
            {
                if (!File.Exists(Path.Combine(output, "pack.json")))
                {
                    throw new IOException($"--update rebakes part of an existing pack, but {output} has none. Bake it in full first.");
                }

                continue;
            }

            if (!Directory.Exists(output)) continue;
            var levelFolders = Directory.EnumerateDirectories(output).Where(f => int.TryParse(Path.GetFileName(f), out _)).ToList();
            if (levelFolders.Count > 0 && !args.Contains("--clean"))
            {
                throw new IOException($"{output} already holds tiles. Add --clean to replace them, or change the recipe's output folders.");
            }

            // A --region bake is for trying settings and clears its folders; a full bake leaves them
            // alone until it has finished (below).
            if (region != null) foreach (string folder in levelFolders) Directory.Delete(folder, recursive: true);
        }

        // A full bake builds each pack in a fresh folder beside it (cover_next and so on) and swaps
        // them in only when everything is done, so the game keeps working packs during the half hour,
        // and a bake that is stopped or crashes changes nothing. On 2026-12-02 one that cleared its
        // folders first was stopped a few minutes in, and left the game with a third of its land
        // cover, colour and water tiles and no colour detail at all.
        string colourCache = recipe.Resolve(recipe.ColourCache ?? Path.ChangeExtension(recipe.Resolve(recipe.ColourOutput), ".colours.bin"));
        var swaps = new List<(string Next, string Final)>();
        if (!update && region == null)
        {
            string Next(string folder)
            {
                string next = folder.TrimEnd('/', '\\') + "_next";
                if (Directory.Exists(next)) Directory.Delete(next, recursive: true);
                swaps.Add((next, folder));
                return next;
            }

            if (!detailOnly)
            {
                recipe.CoverOutput = Next(recipe.Resolve(recipe.CoverOutput));
                recipe.ColourOutput = Next(recipe.Resolve(recipe.ColourOutput));
                recipe.WaterOutput = Next(recipe.Resolve(recipe.WaterOutput));
            }

            recipe.DetailOutput = Next(recipe.Resolve(recipe.DetailOutput));
            Console.WriteLine($"  baking into {string.Join(", ", swaps.Select(s => Path.GetFileName(s.Next)))}, swapped in when done");
        }

        string coverEdits = string.IsNullOrWhiteSpace(recipe.LandCoverEdits) ? null : recipe.Resolve(recipe.LandCoverEdits);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 3L << 30, coverEdits);
        Console.WriteLine($"  land cover: {cover.FileCount} files, {cover.PixelsPerDegree} pixels per degree ({111_195.0 / cover.PixelsPerDegree:0} m)");
        // The unedited land cover: the colours are measured from it, since the picture shows 2021,
        // and the detail leaves out places whose ground was changed.
        using LandCover original = cover.HasEdits ? new LandCover(recipe.Resolve(recipe.LandCover), 512L << 20) : null;
        if (original != null) Console.WriteLine($"  edited land cover from {coverEdits}");

        string imagePath = recipe.Resolve(recipe.ColourImage);
        byte[] picture = PngImage.ReadRgb(imagePath, out int width, out int height);
        string cache = colourCache;
        ColourTable colours;
        if (File.Exists(cache) && !args.Contains("--recolour"))
        {
            colours = ColourTable.Load(cache);
            Console.WriteLine($"  colours of each kind of ground: from {cache}");
        }
        else
        {
            Console.WriteLine($"  measuring the colour of each kind of ground from {Path.GetFileName(imagePath)}");
            colours = ColourTable.Measure(original ?? cover, picture, width, height, recipe.ColourRadiusKm, threads, recipe.ColourForestCap);
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            colours.Save(cache);
            colours.SavePreview(Path.ChangeExtension(cache, ".png"));
            Console.WriteLine($"  saved to {cache}, with a picture of them beside it");
        }

        foreach (var (name, rgb) in recipe.ClassColours)
        {
            int index = Array.IndexOf(Cover.Names, name.ToLowerInvariant());
            if (index < 0) throw new InvalidDataException($"Unknown class \"{name}\" in classColours. Classes: {string.Join(", ", Cover.Names)}.");
            if (rgb is not { Length: 3 }) throw new InvalidDataException($"classColours.{name} needs three numbers, red, green and blue from 0 to 1.");
            colours.SetEverywhere(index, rgb[0], rgb[1], rgb[2]);
        }

        // A repainted cover_colours.png: the distant colour follows it, the detail stays measured
        // against the colours as they were, so the pattern is the ground's own at every zoom.
        ColourTable distantColours = colours;
        string colourEdits = string.IsNullOrWhiteSpace(recipe.CoverColourEdits) ? null : recipe.Resolve(recipe.CoverColourEdits);
        if (colourEdits != null)
        {
            byte[] edited = PngImage.ReadRgb(colourEdits, out _, out _);
            distantColours = colours.WithAtlasEdits(edited, out int changed);
            Console.WriteLine($"  repainted colours: {colourEdits}, {changed} of {ColourTable.AtlasWidth * ColourTable.AtlasHeight * Cover.Count} pixels changed");
        }

        var blocks = new BlockCache(1L << 30);
        string elevationPath = recipe.Resolve(recipe.Elevation.Path ?? throw new InvalidDataException("The elevation source needs a \"path\"."));
        IElevationSource elevation = Directory.Exists(elevationPath)
            ? new TiffFolderSource(elevationPath, blocks, recipe.Elevation)
            : new TiffElevationSource(elevationPath, blocks, recipe.Elevation);
        string levelsPath = string.IsNullOrWhiteSpace(recipe.ElevationEdits) ? null : recipe.Resolve(recipe.ElevationEdits);
        if (levelsPath != null && Directory.Exists(levelsPath) && Directory.EnumerateFiles(levelsPath, "*.tif").Any())
        {
            elevation = new OverlaidElevation(new TiffFolderSource(levelsPath, blocks, recipe.Elevation with { Path = levelsPath }), elevation);
            Console.WriteLine($"  lake water levels from {levelsPath}");
        }

        using LandCover fill = string.IsNullOrWhiteSpace(recipe.LandCoverFill)
            ? null
            : new LandCover(recipe.Resolve(recipe.LandCoverFill), 256L << 20);
        if (fill != null)
        {
            if (fill.PixelsPerDegree != cover.PixelsPerDegree)
            {
                throw new InvalidDataException($"landCoverFill is {fill.PixelsPerDegree} pixels per degree; it must match landCover ({cover.PixelsPerDegree}).");
            }

            Console.WriteLine($"  land cover where WorldCover has none: {fill.FileCount} files in {fill.Name}");
        }

        HashSet<(int Lat, int Lon)> openSquares = string.IsNullOrWhiteSpace(recipe.OpenSquares)
            ? null
            : SquareLimitedSource.ReadSquares(recipe.Resolve(recipe.OpenSquares));
        if (openSquares != null) Console.WriteLine($"  open ground: {openSquares.Count} squares, blended colour to level {recipe.ColourOpenMaxLevel} there");
        if (!detailOnly)
        {
            new SurfaceBaker(recipe, cover, distantColours, elevation, region, fill, update, openSquares).Run(threads);
            // The game draws the close view from exactly what was painted.
            if (colourEdits != null) File.Copy(colourEdits, Path.Combine(recipe.Resolve(recipe.CoverOutput), ColourTable.AtlasFileName), true);
        }
        IWorldPicture detailPicture = new ImagePicture(picture, width, height);
        IWorldPicture sharpPicture = null;
        HashSet<(int Lat, int Lon)> fineSquares = null;
        if (!string.IsNullOrWhiteSpace(recipe.DetailImages))
        {
            var sharp = new TiledPicture(recipe.Resolve(recipe.DetailImages), detailPicture, new BlockCache(1L << 30));
            Console.WriteLine($"  sharper pictures for the detail: {sharp.PartCount}, {111_195.0 / sharp.PerDegree:0} m a pixel");
            if (recipe.DetailImagesEverywhere || (string.IsNullOrWhiteSpace(recipe.DetailFineSquares) && openSquares == null))
            {
                detailPicture = sharp;
                Console.WriteLine($"  used for every detail tile, to level {recipe.DetailMaxLevel}");
            }
            else
            {
                // The sharper picture goes deeper in the bland squares, on open ground and in the
                // squares that fill whole regions and gaps.
                sharpPicture = sharp;
                fineSquares = string.IsNullOrWhiteSpace(recipe.DetailFineSquares)
                    ? new HashSet<(int Lat, int Lon)>()
                    : SquareLimitedSource.ReadSquares(recipe.Resolve(recipe.DetailFineSquares));
                if (openSquares != null) fineSquares.UnionWith(openSquares);
                if (!string.IsNullOrWhiteSpace(recipe.DetailFillSquares))
                {
                    var extra = SquareLimitedSource.ReadSquares(recipe.Resolve(recipe.DetailFillSquares));
                    extra.ExceptWith(fineSquares);
                    fineSquares.UnionWith(extra);
                    Console.WriteLine($"  filling regions and gaps: {extra.Count} more squares");
                }

                Console.WriteLine($"  used to level {recipe.DetailFineMaxLevel} in {fineSquares.Count} squares");
            }
        }

        // Finer light and dark within each kind below DetailMaxLevel in the listed squares, over the
        // sharper pictures everywhere above it (DetailBaker.FineRatio).
        if (!string.IsNullOrWhiteSpace(recipe.DetailFineImages))
        {
            if (string.IsNullOrWhiteSpace(recipe.DetailFineSquares)) throw new InvalidDataException("detailFineImages needs detailFineSquares.");
            var finer = new TiledPicture(recipe.Resolve(recipe.DetailFineImages), null, new BlockCache(1L << 30));
            sharpPicture = finer;
            fineSquares = SquareLimitedSource.ReadSquares(recipe.Resolve(recipe.DetailFineSquares));
            Console.WriteLine($"  finer pictures: {finer.PartCount}, {111_195.0 / finer.PerDegree:0} m a pixel, levels {recipe.DetailMaxLevel + 1}-{recipe.DetailFineMaxLevel} in {fineSquares.Count} squares");
        }

        // Hand-made fixes to the colour picture (PicturePatches), laid over it for the detail only.
        if (!string.IsNullOrWhiteSpace(recipe.PictureEdits))
        {
            var pictureFixes = PicturePatches.Load(recipe.Resolve(recipe.PictureEdits));
            if (pictureFixes.All.Count > 0)
            {
                IWorldPicture sharpOriginal = sharpPicture ?? (detailPicture is TiledPicture ? detailPicture : null);
                if (sharpPicture != null)
                {
                    detailPicture = new PatchedPicture(detailPicture, pictureFixes, sharpOriginal);
                    sharpPicture = new PatchedPicture(sharpPicture, pictureFixes);
                }
                else detailPicture = new PatchedPicture(detailPicture, pictureFixes);
                Console.WriteLine($"  picture patches: {pictureFixes.All.Count} from {recipe.Resolve(recipe.PictureEdits)}");
            }
        }

        PatchMap patches = coverEdits != null && File.Exists(Path.Combine(coverEdits, PatchMap.FileName))
            ? PatchMap.Load(Path.Combine(coverEdits, PatchMap.FileName), cover.PixelsPerDegree)
            : null;
        if (patches != null) Console.WriteLine($"  detail of drained ground copied from where its land was ({patches.Count} patches)");
        new DetailBaker(recipe, cover, colours, elevation, detailPicture, region, sharpPicture, fineSquares, update, original, patches).Run(threads);
        (elevation as IDisposable)?.Dispose();
        foreach (var (next, final) in swaps)
        {
            string old = final.TrimEnd('/', '\\') + "_old";
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            if (Directory.Exists(final)) Directory.Move(final, old);
            Directory.Move(next, final);
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        }

        if (swaps.Count > 0) Console.WriteLine("  swapped the new packs in");

        // A full bake, or one that took in every change, matches its inputs: written down for the next --changed.
        if (manifest != null && (changedRun || swaps.Count > 0)) manifest.Save(manifestPath);
        return 0;
    }

    private static int Plan(string[] args, List<string> positional)
    {
        if (positional.Count < 2) throw new ArgumentException("plan needs a pack folder and a recipe file.");
        Recipe recipe = Recipe.Load(positional[1]);
        if (double.TryParse(Option(args, "--slope"), NumberStyles.Float, CultureInfo.InvariantCulture, out double slope)) recipe.DetailSlope = slope;
        if (double.TryParse(Option(args, "--area"), NumberStyles.Float, CultureInfo.InvariantCulture, out double area)) recipe.DetailAreaKm2 = area;
        int threads = Math.Max(1, Environment.ProcessorCount - 2);
        if (int.TryParse(Option(args, "--list"), out int level))
        {
            return DetailPlan.List(positional[0], level, recipe.DetailSlope, 12, threads);
        }

        return DetailPlan.Run(positional[0], recipe, Option(args, "--map"), Option(args, "--stats"), threads);
    }

    private static int Info(List<string> positional)
    {
        if (positional.Count < 1) throw new ArgumentException("info needs a file or folder.");
        string path = positional[0];

        if (Directory.Exists(path))
        {
            var packs = new TerrainPackSet();
            packs.AddPack(path);
            Console.WriteLine($"Terrain pack {path}: {packs.TileCount} tiles, deepest level {packs.MaxLevel}");
            foreach (var level in packs.AllTiles.GroupBy(id => id.Level).OrderBy(g => g.Key))
            {
                long bytes = level.Sum(id => new FileInfo(packs.PathOf(id)).Length);
                double spacingM = 180.0 / (1 << level.Key) / HeightTile.Intervals * 111_320.0;
                Console.WriteLine($"  level {level.Key,2}: {level.Count(),7} of {TileId.ColumnsAt(level.Key) * TileId.RowsAt(level.Key),8} tiles, " +
                                  $"{bytes / 1e6,8:0.0} MB, one sample every {spacingM:#,0} m");
            }

            return 0;
        }

        if (path.EndsWith(HeightTile.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            HeightTile tile = HeightTile.Decode(File.ReadAllBytes(path));
            Console.WriteLine($"Terrain tile, {HeightTile.Samples} x {HeightTile.Samples} samples, " +
                              $"heights {tile.MinHeight:0.#} to {tile.MaxHeight:0.#} m, {new FileInfo(path).Length:#,0} bytes");
            return 0;
        }

        using TiffFile tiff = TiffFile.Open(path);
        Console.WriteLine($"{Path.GetFileName(path)}: {tiff.Describe()}");
        if (tiff.HasGeoreference)
        {
            Console.WriteLine($"  detail to tile level {SourceMaths.LevelForPixelSize(Math.Min(tiff.PixelSizeX, tiff.PixelSizeY))}");
        }

        return 0;
    }

    private static int Height(List<string> positional)
    {
        if (positional.Count < 3) throw new ArgumentException("height needs a pack folder, a latitude and a longitude.");
        double lat = double.Parse(positional[1], CultureInfo.InvariantCulture);
        double lon = double.Parse(positional[2], CultureInfo.InvariantCulture);
        var packs = new TerrainPackSet();
        packs.AddPack(positional[0]);

        // Walk down to the deepest tile that covers the point.
        var id = new TileId(0, lon < 0 ? 0 : 1, 0);
        if (!packs.Has(id)) throw new IOException("The pack has no level 0 tiles.");
        while (true)
        {
            int childX = lon >= id.West + id.SizeDeg * 0.5 ? 1 : 0;
            int childY = lat >= id.South + id.SizeDeg * 0.5 ? 1 : 0;
            TileId child = id.Child(childX, childY);
            if (!packs.Has(child)) break;
            id = child;
        }

        HeightTile tile = packs.Load(id);
        double column = (lon - id.West) / id.SizeDeg * HeightTile.Intervals;
        double row = (lat - id.South) / id.SizeDeg * HeightTile.Intervals;
        Console.WriteLine($"{tile.SampleBilinear(column, row):0.0} m at {lat}, {lon} (from tile {id})");
        return 0;
    }

    private static int Export(string[] args, List<string> positional)
    {
        if (positional.Count < 6) throw new ArgumentException("export needs: <pack folder> <out.tif> <west> <south> <east> <north>.");
        var source = new PackElevationSource(positional[0]);
        double west = double.Parse(positional[2], CultureInfo.InvariantCulture);
        double south = double.Parse(positional[3], CultureInfo.InvariantCulture);
        double east = double.Parse(positional[4], CultureInfo.InvariantCulture);
        double north = double.Parse(positional[5], CultureInfo.InvariantCulture);
        int level = int.TryParse(Option(args, "--level"), out int l) ? l : source.NativeLevel;

        double tileSize = 180.0 / (1 << level);
        double step = tileSize / HeightTile.Intervals;
        // Snap the box outwards to the sample grid, so exported pixels are exactly stored samples.
        long column0 = (long)Math.Floor((west + 180.0) / step), column1 = (long)Math.Ceiling((east + 180.0) / step);
        long row0 = (long)Math.Floor((south + 90.0) / step), row1 = (long)Math.Ceiling((north + 90.0) / step);
        int width = (int)(column1 - column0 + 1), height = (int)(row1 - row0 + 1);
        if (width <= 1 || height <= 1) throw new ArgumentException("The box is empty.");
        if ((long)width * height > 400_000_000) throw new ArgumentException("That box is too large at this level. Use a smaller box or a lower --level.");

        var pixels = new float[width * height];
        for (long tileY = row0 / HeightTile.Intervals; tileY <= (row1 - 1) / HeightTile.Intervals; tileY++)
        {
            for (long tileX = column0 / HeightTile.Intervals; tileX <= (column1 - 1) / HeightTile.Intervals; tileX++)
            {
                var id = new TileId(level, (int)tileX, (int)tileY);
                if (!id.IsValid) continue;
                var heights = new float[HeightTile.SampleCount];
                Array.Fill(heights, float.NaN);
                source.Fill(id, heights);
                for (int r = 0; r < HeightTile.Samples; r++)
                {
                    long globalRow = tileY * HeightTile.Intervals + r;
                    if (globalRow < row0 || globalRow > row1) continue;
                    for (int c = 0; c < HeightTile.Samples; c++)
                    {
                        long globalColumn = tileX * HeightTile.Intervals + c;
                        if (globalColumn < column0 || globalColumn > column1) continue;
                        // GeoTIFF rows run north to south.
                        pixels[(row1 - globalRow) * width + (globalColumn - column0)] = heights[r * HeightTile.Samples + c];
                    }
                }
            }
        }

        // Each pixel is centred on a sample, so the image edge sits half a pixel outside.
        double imageWest = -180.0 + column0 * step - step * 0.5;
        double imageNorth = -90.0 + row1 * step + step * 0.5;
        TiffFile.WriteFloatGeoTiff(positional[1], width, height, pixels, imageWest, imageNorth, step);
        Console.WriteLine($"Wrote {positional[1]}: {width} x {height} px at level {level}, one pixel every {step * 111_320.0:#,0} m.");
        Console.WriteLine($"To bake an edited copy as a mod, use it as the top source with");
        Console.WriteLine($"  \"onlyBounds\": [{imageWest + step * 0.5:0.######}, {imageNorth - step * (height - 0.5):0.######}, " +
                          $"{imageWest + step * (width - 0.5):0.######}, {imageNorth - step * 0.5:0.######}]");
        return 0;
    }
}
