using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// An era recipe: how the ground of another year differed from WorldCover's 2021. Stored as JSON
/// (comments allowed). Paths are relative to the recipe file. See tools/terrain/README.md.
/// </summary>
public sealed class EraRecipe
{
    public string Name { get; set; } = "Era";

    /// <summary>The WorldCover folder to start from.</summary>
    public string LandCover { get; set; }

    /// <summary>A folder of elevation GeoTIFFs (ETOPO) used to find the shores of refilled lakes.</summary>
    public string Elevation { get; set; }

    /// <summary>Where the edited WorldCover files go (the surface recipe's "landCoverEdits").</summary>
    public string CoverOutput { get; set; }

    /// <summary>Where the water level of each refilled lake goes (the surface recipe's "elevationEdits").</summary>
    public string HeightsOutput { get; set; }

    /// <summary>The year being made. Reservoirs finished after it are drained.</summary>
    public int Year { get; set; } = 1946;

    /// <summary>Lakes that were bigger then, refilled to their water level of the time.</summary>
    public List<LakeEdit> Lakes { get; set; } = new();

    /// <summary>Water drawn by hand (lagoons and marshes), after the lakes.</summary>
    public List<WaterArea> WaterAreas { get; set; } = new();

    /// <summary>Reservoirs, and lakes made by people, drained if they were made after Year.</summary>
    public List<ReservoirEdit> Reservoirs { get; set; } = new();

    /// <summary>
    /// Where the ground heights of the year go (refilled lakes and drained valleys), for the height
    /// recipe to lay over its other sources; null to leave the heights alone.
    /// </summary>
    public string ValleysOutput { get; set; }

    /// <summary>Farmland of the year from HYDE (FarmlandShrink); null to leave farmland as it is.</summary>
    public FarmlandSettings Farmland { get; set; }

    /// <summary>How much smaller towns were (TownShrink); null to leave them as they are.</summary>
    public TownSettings Towns { get; set; }

    /// <summary>Water that was there in Year, which no reservoir may drain with it.</summary>
    public List<KeepPoint> Keep { get; set; } = new();

    public string FilePath { get; private set; }

    public static EraRecipe Load(string path)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        EraRecipe recipe = JsonSerializer.Deserialize<EraRecipe>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("The recipe file is empty.");
        recipe.FilePath = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(recipe.LandCover) || string.IsNullOrWhiteSpace(recipe.Elevation)
            || string.IsNullOrWhiteSpace(recipe.CoverOutput) || string.IsNullOrWhiteSpace(recipe.HeightsOutput))
        {
            throw new InvalidDataException("An era recipe needs \"landCover\", \"elevation\", \"coverOutput\" and \"heightsOutput\".");
        }

        foreach (LakeEdit lake in recipe.Lakes)
        {
            if (lake.Seed is not { Length: 2 } || lake.Bounds is not { Length: 4 })
            {
                throw new InvalidDataException($"Lake \"{lake.Name}\" needs a \"seed\" [longitude, latitude] and \"bounds\" [west, south, east, north].");
            }
        }

        foreach (ReservoirEdit reservoir in recipe.Reservoirs)
        {
            if ((reservoir.Dam is not { Length: 2 } && !reservoir.AllWater) || reservoir.Bounds is not { Length: 4 })
            {
                throw new InvalidDataException($"Reservoir \"{reservoir.Name}\" needs a \"dam\" [longitude, latitude] and \"bounds\" [west, south, east, north].");
            }
        }

        return recipe;
    }

    public string Resolve(string path) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FilePath)!, path));
}

/// <summary>
/// A lake refilled to a water level: every point inside the bounds that is no higher than the
/// level and joined to the seed by such points becomes water.
/// </summary>
public sealed class LakeEdit
{
    public string Name { get; set; }

    /// <summary>The water level, in metres above sea level.</summary>
    public double Level { get; set; }

    /// <summary>A point in the lake, as [longitude, latitude].</summary>
    public double[] Seed { get; set; }

    /// <summary>The box the lake may fill, as [west, south, east, north], so it cannot spill into lowlands beyond.</summary>
    public double[] Bounds { get; set; }

    /// <summary>The lake's area at the time in km², if known, to compare with the result.</summary>
    public double? AreaKm2 { get; set; }

    /// <summary>How fast the water level drops outside the bounds, in metres per km.</summary>
    public double TaperMPerKm { get; set; } = 1.0;
}

/// <summary>
/// Water drawn by hand: a lagoon or marsh bigger in the year than now, given as an outline. Land
/// inside it no higher than MaxHeightM (in ETOPO) becomes water, so the shore follows the lie of
/// the land rather than the drawn line, and towns of the year and higher ground stay as islands.
/// For water whose level a flood fill can't find, such as coastal lagoons at sea level, where
/// filling to their level would flood the whole coast.
/// </summary>
public sealed class WaterArea
{
    public string Name { get; set; }

    /// <summary>The outline, as [longitude, latitude] points.</summary>
    public double[][] Outline { get; set; }

    /// <summary>The highest ground that becomes water, in metres.</summary>
    public double MaxHeightM { get; set; } = 2.0;

    /// <summary>The area at the time in km², if known, to compare with the result.</summary>
    public double? AreaKm2 { get; set; }

    public double[] Bounds => new[] { Outline.Min(p => p[0]), Outline.Min(p => p[1]), Outline.Max(p => p[0]), Outline.Max(p => p[1]) };
}

/// <summary>
/// A reservoir, drained back to the river it drowned: the water inside the bounds joined to the
/// dam becomes the land round it again, except for a river along the middle of the old valley.
/// </summary>
public sealed class ReservoirEdit
{
    public string Name { get; set; }

    /// <summary>The year the dam was finished (or the lake first filled).</summary>
    public int Year { get; set; }

    /// <summary>The dam, as [longitude, latitude]; the nearest water to it is the reservoir.</summary>
    public double[] Dam { get; set; }

    /// <summary>A box round the whole reservoir, as [west, south, east, north].</summary>
    public double[] Bounds { get; set; }

    /// <summary>
    /// How wide the river was before the dam, in metres. Rivers leaving the bounds are carried
    /// through the drained valley to the dam at their own width, up to this.
    /// </summary>
    public double RiverWidthM { get; set; } = 300;

    /// <summary>
    /// Water counts as one reservoir across gaps of land up to this many pixels minus one wide, for
    /// reservoirs in canyons narrower than the land cover's 148 m pixels, which break into pieces.
    /// </summary>
    public int BridgePixels { get; set; } = 1;

    /// <summary>
    /// Places, as [longitude, latitude], where a river comes in that the land cover breaks into
    /// pieces, so it is not found by itself: a river is drawn from each to the dam.
    /// </summary>
    public double[][] Inflows { get; set; }

    /// <summary>How far across a dam, or a gap of dry ground, a river outside the reservoir is joined to it, in km.</summary>
    public double LinkKm { get; set; } = 2.0;

    /// <summary>Not a dammed river but a lake that filled a dry hollow: every bit of water in the bounds goes, with no river.</summary>
    public bool AllWater { get; set; }

    /// <summary>The reservoir's area in km², if known, to compare with the result.</summary>
    public double? AreaKm2 { get; set; }
}

/// <summary>A point in water that was there in the year being made: an older reservoir, or a natural lake.</summary>
public sealed class KeepPoint
{
    public string Name { get; set; }

    /// <summary>[longitude, latitude], in the water.</summary>
    public double[] Point { get; set; }
}

/// <summary>
/// "terrain era": makes edited copies of the WorldCover files for another year, which the surface
/// bake then reads in place of the originals (the surface recipe's "landCoverEdits").
/// </summary>
public static class EraEdits
{
    /// <param name="region">
    /// Only redo the land cover squares inside these boxes [west, south, east, north], widened to
    /// whole squares and to every lake and reservoir it touches; the rest stays as the last run
    /// left it. For checking a change quickly: near the edge of the box, the towns and fields can
    /// come out a little differently from a whole-world run, which sees the land round them before
    /// its towns and fields change.
    /// </param>
    public static int Run(EraRecipe recipe, bool towns = true, bool farmland = true, double[][] region = null, string from = null)
    {
        string coverOutput = recipe.Resolve(recipe.CoverOutput);
        string heightsOutput = recipe.Resolve(recipe.HeightsOutput);
        string coverFinal = coverOutput;

        // --from towns or farmland: start from the result of the steps before, kept by the last
        // whole-world run in the "steps" folder of the land cover output, and redo only that step
        // and the ones after it. The farmland alone takes about 5 minutes against 15 for everything.
        string startStep = from?.ToLowerInvariant();
        if (startStep != null && startStep != "towns" && startStep != "farmland") throw new ArgumentException("--from takes towns or farmland.");
        if (startStep != null && region != null) throw new ArgumentException("--from redoes the whole world from a step; leave out --region.");
        string resumeFrom = startStep == "towns" ? "lakes" : startStep == "farmland" ? "towns" : null;
        if (resumeFrom != null && !File.Exists(Path.Combine(coverFinal, StepsFolder, resumeFrom, PatchMap.FileName)))
        {
            throw new InvalidDataException($"--from {startStep} needs the results of the steps before it, which a whole-world run of terrain era keeps in " +
                $"{Path.Combine(coverFinal, StepsFolder)}: run it once without --from.");
        }
        // A whole-world run writes into fresh folders beside the real ones (worldcover_1946_next
        // and so on) and swaps them in only when it has finished, so a run that is stopped or
        // crashes leaves the last good edits in place. On 2026-12-02 one that cleared its folders
        // first was stopped, and left only the lakes and reservoirs, with no towns or farmland.
        var staged = new List<(string Next, string Final)>();
        string Staged(string folder)
        {
            if (region != null) return folder;
            string next = folder.TrimEnd('/', '\\') + "_next";
            if (Directory.Exists(next)) Directory.Delete(next, recursive: true);
            Directory.CreateDirectory(next);
            staged.Add((next, folder));
            return next;
        }

        coverOutput = Staged(coverOutput);
        if (resumeFrom == null) heightsOutput = Staged(heightsOutput);
        Console.WriteLine($"Era: {recipe.Name}" + (startStep != null ? $", from the {startStep}" : ""));
        if (resumeFrom != null)
        {
            // The land cover as the earlier steps left it, and those steps' results for next time.
            foreach (string file in Directory.EnumerateFiles(Path.Combine(coverFinal, StepsFolder, resumeFrom)))
            {
                File.Copy(file, Path.Combine(coverOutput, Path.GetFileName(file)));
            }

            foreach (string step in Steps.TakeWhile(s => s != startStep))
            {
                string to = Path.Combine(coverOutput, StepsFolder, step);
                Directory.CreateDirectory(to);
                foreach (string file in Directory.EnumerateFiles(Path.Combine(coverFinal, StepsFolder, step))) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }

        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        HashSet<(int Column, int Row)> only = null;
        List<LakeEdit> lakes = recipe.Lakes;
        List<WaterArea> waterAreas = recipe.WaterAreas ?? new();
        List<ReservoirEdit> reservoirs = recipe.Reservoirs;
        if (region != null)
        {
            // The squares the box touches, then every lake and reservoir touching those, whole
            // (a lake may spill up to TaperKm past its bounds), until nothing more is added.
            only = new HashSet<(int Column, int Row)>();
            foreach (double[] box in region) only.UnionWith(SquaresIn(box, 0));
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (LakeEdit lake in recipe.Lakes)
                {
                    var squares = SquaresIn(lake.Bounds, TaperKm / 111.0 + 0.05);
                    if (squares.Overlaps(only) && !squares.IsSubsetOf(only)) { only.UnionWith(squares); grew = true; }
                }

                foreach (ReservoirEdit reservoir in recipe.Reservoirs)
                {
                    var squares = SquaresIn(reservoir.Bounds, 0.05);
                    if (squares.Overlaps(only) && !squares.IsSubsetOf(only)) { only.UnionWith(squares); grew = true; }
                }

                foreach (WaterArea area in recipe.WaterAreas ?? new())
                {
                    var squares = SquaresIn(area.Bounds, 0.05);
                    if (squares.Overlaps(only) && !squares.IsSubsetOf(only)) { only.UnionWith(squares); grew = true; }
                }
            }

            lakes = recipe.Lakes.Where(l => SquaresIn(l.Bounds, 0).Overlaps(only)).ToList();
            waterAreas = waterAreas.Where(a => SquaresIn(a.Bounds, 0).Overlaps(only)).ToList();
            reservoirs = recipe.Reservoirs.Where(r => SquaresIn(r.Bounds, 0).Overlaps(only)).ToList();
            Console.WriteLine($"  only {only.Count} land cover squares, with {lakes.Count} lakes and {reservoirs.Count} reservoirs");

            // Those squares start again from WorldCover; the rest keep the last run's edits.
            foreach (var (column, row) in only)
            {
                string name = cover.FileNameOf(column, row);
                if (name != null && File.Exists(Path.Combine(coverOutput, name))) File.Delete(Path.Combine(coverOutput, name));
            }
        }
        else if (resumeFrom == null)
        {
            // Start clean, so a lake taken out of the recipe is gone from the output too.
            foreach (string folder in new[] { coverOutput, heightsOutput })
            {
                Directory.CreateDirectory(folder);
                foreach (string file in Directory.EnumerateFiles(folder, "*.tif")) File.Delete(file);
            }
        }

        string patchFile = Path.Combine(coverOutput, PatchMap.FileName);
        var patches = File.Exists(patchFile) && (only != null || resumeFrom != null) ? PatchMap.Load(patchFile, cover.PixelsPerDegree) : new PatchMap(cover.PixelsPerDegree);
        if (only != null) patches.RemoveIn(only);

        // Keeps a step's result in steps/<step>, for --from: a whole-world run keeps all of it, and
        // a run over a region updates its squares there, so later steps can start from it.
        void SaveStep(string step)
        {
            string dir = Path.Combine(coverOutput, StepsFolder, step);
            if (only == null)
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
                foreach (string file in Directory.EnumerateFiles(coverOutput, "*.tif")) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
                string cutoffFile = Path.Combine(coverOutput, TownShrink.CutoffsFile);
                if (File.Exists(cutoffFile)) File.Copy(cutoffFile, Path.Combine(dir, TownShrink.CutoffsFile));
                patches.Save(Path.Combine(dir, PatchMap.FileName));
                return;
            }

            string keptPatches = Path.Combine(dir, PatchMap.FileName);
            if (!File.Exists(keptPatches)) return;
            foreach (var (column, row) in only)
            {
                string name = cover.FileNameOf(column, row);
                if (name == null) continue;
                string target = Path.Combine(dir, name), source = Path.Combine(coverOutput, name);
                if (File.Exists(target)) File.Delete(target);
                if (File.Exists(source)) File.Copy(source, target);
            }

            var kept = PatchMap.Load(keptPatches, cover.PixelsPerDegree);
            kept.ReplaceIn(patches, only);
            kept.Save(keptPatches);
        }

        int written;
        if (resumeFrom == null)
        {
            var cache = new BlockCache(1L << 30);
            var heightFiles = Directory.EnumerateFiles(recipe.Resolve(recipe.Elevation), "*.tif").Select(TiffFile.Open).ToList();
            var working = new WorkingCover(cover);

            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (LakeEdit lake in lakes) Refill(lake, working, heightFiles, cache, heightsOutput);
            foreach (WaterArea area in waterAreas) Flood(area, working, heightFiles, cache);

            // The ground heights of the year, for the height pack: drained valleys carved down to their
            // old rivers (CarveValley). Refilled lakes are left out: their levels mark every height cell
            // that touches the lake, which would flatten steep shores, and the water pack draws them anyway.
            ValleyHeights valleys = null;
            if (!string.IsNullOrWhiteSpace(recipe.ValleysOutput))
            {
                string folder = Staged(recipe.Resolve(recipe.ValleysOutput));
                Directory.CreateDirectory(folder);
                if (only == null) foreach (string file in Directory.EnumerateFiles(folder, "*.tif")) File.Delete(file);
                valleys = new ValleyHeights(folder, heightFiles, cache);
            }

            int skipped = 0;
            foreach (ReservoirEdit reservoir in reservoirs)
            {
                if (reservoir.Year > recipe.Year) Drain(reservoir, working, patches, recipe.Keep, valleys);
                else skipped++;
            }

            if (skipped > 0) Console.WriteLine($"  {skipped} reservoirs already there in {recipe.Year}, left as they are");

            written = working.Save(coverOutput);
            Console.WriteLine($"  lakes and reservoirs done in {timer.Elapsed.TotalMinutes:0.0} min");
            foreach (TiffFile file in heightFiles) file.Dispose();
            SaveStep("lakes");
        }
        else
        {
            written = Directory.EnumerateFiles(coverOutput, "*.tif").Count();
        }

        if (recipe.Towns != null && towns && startStep != "farmland")
        {
            TownShrink.Run(recipe.Towns, recipe.Resolve(recipe.LandCover), coverOutput, patches, only);
            SaveStep("towns");
        }

        if (recipe.Farmland != null && towns && farmland) FarmlandShrink.Run(recipe.Farmland, recipe.Year, recipe.Resolve(recipe.LandCover), coverOutput, patches, recipe.Resolve, only);
        patches.Save(patchFile);

        // Swap the finished folders in, keeping the old ones until the new ones are in place.
        foreach (var (next, final) in staged)
        {
            string old = final.TrimEnd('/', '\\') + "_old";
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            if (Directory.Exists(final)) Directory.Move(final, old);
            Directory.Move(next, final);
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        }

        Console.WriteLine($"  {written} edited land cover files in {coverFinal}, and {patches.Count} copied patches in {PatchMap.FileName}");
        // A whole run from the start matches the recipe everywhere, so --changed can compare with it.
        if (region == null && startStep == null && towns && farmland) File.Copy(recipe.FilePath, Path.Combine(coverFinal, EraChanges.LastRecipeFile), overwrite: true);
        Profile.Print();
        return 0;
    }

    /// <summary>
    /// terrain era --changed: redoes only what the recipe changed since the last whole run (or
    /// the last --changed run), by comparing it with the copy that run kept (EraChanges): changed
    /// lakes, reservoirs, keep points and hand corrections by region, changed town or farmland
    /// settings with --from. --record keeps the recipe as it is without running anything, for
    /// when the output already matches it.
    /// </summary>
    public static int RunChanged(EraRecipe recipe, bool record)
    {
        string cover = recipe.Resolve(recipe.CoverOutput);
        string last = Path.Combine(cover, EraChanges.LastRecipeFile);
        if (record)
        {
            Directory.CreateDirectory(cover);
            File.Copy(recipe.FilePath, last, overwrite: true);
            Console.WriteLine($"Kept the recipe as it is in {last}: the next --changed run compares with it.");
            return 0;
        }

        if (!File.Exists(last))
        {
            throw new InvalidDataException($"--changed compares with the recipe of the last whole run, kept in {last}, and there is none. " +
                "Run terrain era once without --changed, or add --record if the output already matches the recipe.");
        }

        EraChanges.Plan plan = EraChanges.Compare(recipe, EraRecipe.Load(last));
        if (plan.Nothing)
        {
            Console.WriteLine("Era: nothing in the recipe changed since the last run.");
            return 0;
        }

        foreach (string reason in plan.Reasons) Console.WriteLine($"  changed: {reason}");
        if (plan.Whole) Run(recipe);
        else
        {
            if (plan.Boxes.Count > 0)
            {
                Console.WriteLine($"  redoing {plan.Boxes.Count} boxes of squares");
                Run(recipe, region: plan.Boxes.ToArray());
            }

            if (plan.From != null)
            {
                Console.WriteLine($"  redoing the whole world from the {plan.From}");
                Run(recipe, from: plan.From);
            }
        }

        File.Copy(recipe.FilePath, last, overwrite: true);
        Console.WriteLine("  Next, terrain surface ... --changed and terrain bake ... --changed put the changes into the packs.");
        return 0;
    }

    /// <summary>The land cover squares (column from 180 W, row from 90 S) a box touches, widened by pad degrees.</summary>
    private static HashSet<(int Column, int Row)> SquaresIn(double[] box, double pad)
    {
        var squares = new HashSet<(int Column, int Row)>();
        int span = LandCover.FileSpanDeg;
        int c0 = (int)Math.Floor((box[0] - pad + 180) / span), c1 = (int)Math.Floor((box[2] + pad + 180 - 1e-9) / span);
        int r0 = Math.Max((int)Math.Floor((box[1] - pad + 90) / span), 0), r1 = Math.Min((int)Math.Floor((box[3] + pad + 90 - 1e-9) / span), 180 / span - 1);
        for (int r = r0; r <= r1; r++)
        {
            for (int c = c0; c <= c1; c++) squares.Add((((c % (360 / span)) + 360 / span) % (360 / span), r));
        }

        return squares;
    }

    /// <summary>A water area (WaterArea): land inside the outline and no higher than its height becomes water, except towns.</summary>
    private static void Flood(WaterArea area, WorkingCover working, List<TiffFile> heightFiles, BlockCache cache)
    {
        int perDegree = working.PixelsPerDegree;
        double[] b = area.Bounds;
        long x0 = (long)Math.Floor((b[0] + 180.0) * perDegree), x1 = (long)Math.Ceiling((b[2] + 180.0) * perDegree);
        long y0 = (long)Math.Floor((90.0 - b[3]) * perDegree), y1 = (long)Math.Ceiling((90.0 - b[1]) * perDegree);
        HeightGrid heights = HeightGrid.Load(heightFiles, cache, b[0], b[1], b[2], b[3]);
        double[][] ring = area.Outline;
        // Inside the outline by more than a margin that wanders between 0 and 3 km: on flat ground
        // low enough everywhere (Lake Maryut), the shore otherwise ran along the drawn line.
        bool Inside(double lon, double lat)
        {
            bool inside = false;
            double nearestKm = double.MaxValue, cos = Math.Cos(lat * Math.PI / 180);
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                double xi = ring[i][0], yi = ring[i][1], xj = ring[j][0], yj = ring[j][1];
                if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;
                double ax = (xi - lon) * cos * 111.195, ay = (yi - lat) * 111.195, bx = (xj - lon) * cos * 111.195, by = (yj - lat) * 111.195;
                double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
                double t = len > 0 ? Math.Clamp(-(ax * dx + ay * dy) / len, 0, 1) : 0;
                nearestKm = Math.Min(nearestKm, Math.Sqrt(Math.Pow(ax + t * dx, 2) + Math.Pow(ay + t * dy, 2)));
            }

            if (!inside) return false;
            double noise = 0.6 * Math.Sin(lon * 61.7 + Math.Cos(lat * 37.3) * 2.1) + 0.4 * Math.Sin(lat * 83.9 + lon * 29.3);
            return nearestKm > 1.5 + 1.5 * noise;
        }

        double total = 0, added = 0;
        for (long y = y0; y < y1; y++)
        {
            double lat = 90.0 - (y + 0.5) / perDegree;
            double pixelKm2 = Math.Pow(111.195 / perDegree, 2) * Math.Cos(lat * Math.PI / 180.0);
            for (long x = x0; x < x1; x++)
            {
                double lon = (x + 0.5) / perDegree - 180.0;
                if (!Inside(lon, lat)) continue;
                byte kind = working.Get(x, y);
                if (kind == Cover.Water)
                {
                    total += pixelKm2;
                    continue;
                }

                // Bare sand stays: the bars and dunes between a lagoon and the sea are under 2 m in ETOPO's
                // 463 m cells, and flooding them joined Lake Burullus to the sea.
                if (kind is Cover.Built or Cover.Bare || kind >= Cover.Count || heights.Sample(lon, lat) > area.MaxHeightM) continue;
                working.Set(x, y, Cover.Water);
                total += pixelKm2;
                added += pixelKm2;
            }
        }

        string expected = area.AreaKm2 is { } known ? $" (about {known:#,0} then)" : "";
        Console.WriteLine($"  {area.Name}: {total:#,0} square km of water{expected}, {added:#,0} square km of it dry land in 2021");
    }

    private static void Refill(LakeEdit lake, WorkingCover working, List<TiffFile> heightFiles, BlockCache cache, string heightsOutput)
    {
        int perDegree = working.PixelsPerDegree;
        double west = lake.Bounds[0], south = lake.Bounds[1], east = lake.Bounds[2], north = lake.Bounds[3];

        // Outside the bounds the water may go on, but its level drops by TaperMPerKm for every km
        // beyond them, so where the bounds cut across low ground the shore still follows the lie of
        // the land rather than a straight line. It stops altogether TaperKm beyond them.
        double kmPerDegree = 111.195;
        double cosMid = Math.Cos((south + north) * 0.5 * Math.PI / 180.0);
        double outerWest = west - TaperKm / (kmPerDegree * cosMid), outerEast = east + TaperKm / (kmPerDegree * cosMid);
        double outerSouth = south - TaperKm / kmPerDegree, outerNorth = north + TaperKm / kmPerDegree;
        long x0 = (long)Math.Floor((outerWest + 180.0) * perDegree), x1 = (long)Math.Ceiling((outerEast + 180.0) * perDegree);
        long y0 = (long)Math.Floor((90.0 - outerNorth) * perDegree), y1 = (long)Math.Ceiling((90.0 - outerSouth) * perDegree);
        int width = (int)(x1 - x0), height = (int)(y1 - y0);
        HeightGrid heights = HeightGrid.Load(heightFiles, cache, outerWest, outerSouth, outerEast, outerNorth);

        float level = (float)lake.Level;
        int seedX = (int)Math.Floor((lake.Seed[0] + 180.0) * perDegree - x0);
        int seedY = (int)Math.Floor((90.0 - lake.Seed[1]) * perDegree - y0);
        if (seedX < 0 || seedY < 0 || seedX >= width || seedY >= height) throw new InvalidDataException($"{lake.Name}: the seed is outside the bounds.");

        double Longitude(int x) => (x0 + x + 0.5) / perDegree - 180.0;
        double Latitude(int y) => 90.0 - (y0 + y + 0.5) / perDegree;
        float LevelAt(int x, int y)
        {
            double lon = Longitude(x), lat = Latitude(y);
            double dx = Math.Max(Math.Max(west - lon, lon - east), 0) * kmPerDegree * Math.Cos(lat * Math.PI / 180.0);
            double dy = Math.Max(Math.Max(south - lat, lat - north), 0) * kmPerDegree;
            double outside = Math.Sqrt(dx * dx + dy * dy);
            return outside >= TaperKm ? float.NegativeInfinity : level - (float)(lake.TaperMPerKm * outside);
        }

        // Water already there counts as part of the lake up to CloseAboveM above it: modern ponds,
        // such as the salt pans of the Dead Sea's southern basin, stand a little above its old level.
        bool Below(int x, int y)
        {
            float ground = heights.Sample(Longitude(x), Latitude(y)), limit = LevelAt(x, y);
            return ground <= limit || (ground <= limit + CloseAboveM && working.Get(x0 + x, y0 + y) == Cover.Water);
        }
        if (!Below(seedX, seedY))
        {
            throw new InvalidDataException(
                $"{lake.Name}: the ground at the seed is {heights.Sample(lake.Seed[0], lake.Seed[1]):0} m, above the water level {level} m. Move the seed into the lake.");
        }

        // Flood from the seed through every point no higher than the water level (4 neighbours, so
        // the water cannot slip through diagonal gaps between hills).
        var flooded = new bool[width * height];
        var queue = new Queue<int>();
        flooded[seedY * width + seedX] = true;
        queue.Enqueue(seedY * width + seedX);
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            int x = at % width, y = at / width;
            void Try(int nx, int ny)
            {
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) return;
                int n = ny * width + nx;
                if (flooded[n] || !Below(nx, ny)) return;
                flooded[n] = true;
                queue.Enqueue(n);
            }

            Try(x - 1, y);
            Try(x + 1, y);
            Try(x, y - 1);
            Try(x, y + 1);
        }

        // Close gaps up to two pixels wide (about 300 m): the walls of modern salt ponds and the
        // like, which would otherwise stay as thin lines of land across the water. Only ground no
        // more than CloseAboveM above the water is closed, so real islands and headlands stay.
        bool[] closed = Erode(Dilate(flooded, width, height, ClosePixels), width, height, ClosePixels);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = y * width + x;
                if (closed[at] && !flooded[at] && heights.Sample(Longitude(x), Latitude(y)) <= LevelAt(x, y) + CloseAboveM) flooded[at] = true;
            }
        }

        // Fill specks of land the water closes round that are smaller than HoleKm2, such as the
        // crests of pond walls that stand higher than CloseAboveM.
        FillHoles(flooded, width, height, (int)(HoleKm2 / Math.Pow(kmPerDegree / perDegree, 2) / cosMid));

        // Turn it to water, and note the level on the height grid under it.
        double pixelDeg = 1.0 / perDegree;
        double area = 0, newArea = 0;
        var levels = new float[heights.Width * heights.Height];
        Array.Fill(levels, float.NaN);
        bool touchesEdge = false;
        for (int y = 0; y < height; y++)
        {
            double latitude = Latitude(y);
            double pixelKm2 = pixelDeg * 111.195 * pixelDeg * 111.195 * Math.Cos(latitude * Math.PI / 180.0);
            for (int x = 0; x < width; x++)
            {
                if (!flooded[y * width + x]) continue;
                if (x == 0 || y == 0 || x == width - 1 || y == height - 1) touchesEdge = true;
                area += pixelKm2;
                if (working.Get(x0 + x, y0 + y) != Cover.Water)
                {
                    newArea += pixelKm2;
                    working.Set(x0 + x, y0 + y, Cover.Water);
                }

                levels[heights.IndexOf(Longitude(x), latitude)] = level;
            }
        }

        string slug = string.Concat(lake.Name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        TiffFile.WriteFloatGeoTiff(Path.Combine(heightsOutput, $"lake_{slug}.tif"), heights.Width, heights.Height, levels, heights.West, heights.North, heights.Pixel);
        string expected = lake.AreaKm2 is { } known ? $" (about {known:#,0} at the time)" : "";
        Console.WriteLine($"  {lake.Name} at {lake.Level:0.#} m: {area:#,0} square km of water{expected}, {newArea:#,0} square km of it dry land in 2021");
        if (touchesEdge) Console.WriteLine($"    the water reaches the edge of the bounds: check it has not spilled into lowlands beyond");
    }

    /// <summary>How far from the dam's given place the reservoir may start, in metres.</summary>
    private const double DamSnapM = 5000;

    /// <summary>How strongly a carved river keeps to the middle of the drained valley.</summary>
    private const float MiddlePull = 100f;

    /// <summary>How much the river winds across a wide floor; its bends are about six river-widths across (bendPixels in Drain).</summary>
    private const float Meander = 1.5f;

    /// <summary>How far a box grows on a side where it cuts across a reservoir, and how many times.</summary>
    private const double GrowDeg = 0.25;
    private const int MaxGrow = 4;

    private static void Drain(ReservoirEdit reservoir, WorkingCover working, PatchMap patches, List<KeepPoint> keeps, ValleyHeights heights)
    {
        int perDegree = working.PixelsPerDegree;
        double pixelM = 111_195.0 / perDegree;
        double[] bounds = (double[])reservoir.Bounds.Clone();
        int bridge = Math.Max(reservoir.BridgePixels, 1);
        var grown = new List<string>();

        // Find the reservoir; if the box cuts across it, grow the box on that side and look again.
        long x0, y0;
        int width, height, n, root;
        byte[] kinds;
        bool[] region;
        List<List<int>> ends;
        while (true)
        {
            x0 = (long)Math.Floor((bounds[0] + 180.0) * perDegree);
            long x1 = (long)Math.Ceiling((bounds[2] + 180.0) * perDegree);
            y0 = (long)Math.Floor((90.0 - bounds[3]) * perDegree);
            long y1 = (long)Math.Ceiling((90.0 - bounds[1]) * perDegree);
            width = (int)(x1 - x0);
            height = (int)(y1 - y0);
            n = width * height;
            kinds = new byte[n];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++) kinds[y * width + x] = working.Get(x0 + x, y0 + y);
            }

            region = FindReservoir(reservoir, kinds, width, height, x0, y0, perDegree, bridge, out root);
            if (region == null)
            {
                Console.WriteLine($"  {reservoir.Name}: no water within {DamSnapM / 1000:0} km of the dam, left alone. Check the dam's place.");
                return;
            }

            // Never drain water that was there in the year being made, such as an older reservoir
            // the water joins across a dam, or a natural lake.
            foreach (KeepPoint keep in keeps)
            {
                int kx = (int)Math.Floor((keep.Point[0] + 180.0) * perDegree - x0), ky = (int)Math.Floor((90.0 - keep.Point[1]) * perDegree - y0);
                if (kx < 0 || ky < 0 || kx >= width || ky >= height || !region[ky * width + kx]) continue;
                if (reservoir.AllWater)
                {
                    // All the water in the box goes, except the body of water this point is in.
                    var spare = new Queue<int>();
                    region[ky * width + kx] = false;
                    spare.Enqueue(ky * width + kx);
                    while (spare.Count > 0)
                    {
                        int at = spare.Dequeue();
                        foreach (int nb in Neighbours4(at % width, at / width, width, height))
                        {
                            if (!region[nb]) continue;
                            region[nb] = false;
                            spare.Enqueue(nb);
                        }
                    }

                    Console.WriteLine($"  {reservoir.Name}: left {keep.Name} as it was");
                    continue;
                }

                Console.WriteLine($"  {reservoir.Name}: its water joins {keep.Name}, which was there in the year being made, so it was left alone. Narrow its bounds.");
                return;
            }

            ends = reservoir.AllWater ? new List<List<int>>() : EdgeGroups(region, width, height);
            var sides = new HashSet<string>();
            foreach (List<int> end in ends)
            {
                if (end.Count * pixelM > 3 * reservoir.RiverWidthM) sides.Add(SideOf(end[end.Count / 2], width, height));
            }

            if (sides.Count == 0 || grown.Count >= MaxGrow) break;
            if (sides.Contains("west")) bounds[0] -= GrowDeg;
            if (sides.Contains("south")) bounds[1] -= GrowDeg;
            if (sides.Contains("east")) bounds[2] += GrowDeg;
            if (sides.Contains("north")) bounds[3] += GrowDeg;
            grown.Add(string.Join(" and ", sides.OrderBy(s => s)));
        }

        // The river: from every place the water leaves the box (the river coming in and going
        // out, and any big side river) to the dam, along the middle of the old valley.
        var channel = new bool[n];
        var links = new List<(int Ax, int Ay, int Bx, int By, double Radius)>();
        var painted = new List<int>();
        bool mainStem = false;
        var warnings = new List<string>();
        if (!reservoir.AllWater)
        {
            int[] shore = DistanceFromShore(region, width, height);
            // Bends about six river-widths across, as real meanders are, and the rivers to draw.
            float bendPixels = Math.Clamp(6f * (float)(reservoir.RiverWidthM / pixelM), 12f, 60f);
            var rivers = new List<(int From, double Radius)>();
            var cost = new float[n];
            var previous = new int[n];
            Array.Fill(cost, float.MaxValue);
            Array.Fill(previous, -1);
            var open = new PriorityQueue<int, float>();
            cost[root] = 0;
            open.Enqueue(root, 0);
            while (open.TryDequeue(out int at, out float c))
            {
                if (c > cost[at]) continue;
                int x = at % width, y = at / width;
                for (int dy = -bridge; dy <= bridge; dy++)
                {
                    for (int dx = -bridge; dx <= bridge; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                        int nb = ny * width + nx;
                        if (!region[nb]) continue;
                        // Dearer near the shore, so the river keeps to the middle of the valley, and
                        // dearer or cheaper by smooth noise a few km across, so across a wide floor it
                        // winds in bends rather than running dead straight.
                        float wander = Meander * (ValueNoise((x0 + nx) / bendPixels, (y0 + ny) / bendPixels, 7) + 1f);
                        float step = MathF.Sqrt(dx * dx + dy * dy) * (1f + MiddlePull / (shore[nb] * (float)shore[nb]) + wander);
                        if (c + step >= cost[nb]) continue;
                        cost[nb] = c + step;
                        previous[nb] = at;
                        open.Enqueue(nb, c + step);
                    }
                }
            }

            foreach (List<int> end in ends)
            {
                double crossingM = end.Count * pixelM;
                int mid = end[end.Count / 2];
                if (crossingM > 3 * reservoir.RiverWidthM)
                {
                    int mx = mid % width, my = mid / width;
                    string side = SideOf(mid, width, height);
                    double along = side is "north" or "south" ? (x0 + mx + 0.5) / perDegree - 180.0 : 90.0 - (y0 + my + 0.5) / perDegree;
                    warnings.Add($"the {side} edge still cuts across {crossingM / 1000:0.0} km of water at {along:0.00}: check the bounds there");
                }

                double radius = Math.Max(Math.Min(crossingM, reservoir.RiverWidthM) / pixelM * 0.5, 0.5);
                rivers.Add((mid, radius));
                painted.Add(mid);
            }

            // Rivers that meet the reservoir across a dam rather than across the edge of the box:
            // the river below the dam, and another reservoir upstream. Each is joined to the river
            // through the valley, with a short link across the dam.
            double linkRadius = Math.Max(reservoir.RiverWidthM / pixelM * 0.5, 0.5);
            foreach (var (from, to) in RiversAcrossDams(region, working, x0, y0, width, height, perDegree, reservoir.LinkKm))
            {
                rivers.Add((from, linkRadius));
                painted.Add(from);
                links.Add((from % width, from / width, to.X, to.Y, linkRadius));
            }

            // Rivers named in the recipe: from the reservoir pixel nearest each to the dam, and a
            // link from there to the place given.
            foreach (double[] inflow in reservoir.Inflows ?? Array.Empty<double[]>())
            {
                int ix = (int)Math.Floor((inflow[0] + 180.0) * perDegree - x0), iy = (int)Math.Floor((90.0 - inflow[1]) * perDegree - y0);
                int nearest = -1;
                long bestD = long.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    if (!region[i]) continue;
                    long ddx = i % width - ix, ddy = i / width - iy, d = ddx * ddx + ddy * ddy;
                    if (d < bestD)
                    {
                        bestD = d;
                        nearest = i;
                    }
                }

                if (nearest < 0) continue;
                rivers.Add((nearest, linkRadius));
                links.Add((nearest % width, nearest / width, ix, iy, linkRadius));
                painted.Add(nearest);
            }

            // Where the river coming in is too narrow for the land cover to show, nothing above
            // marks where it was: draw the main stem from the far end of the longest arm to the
            // dam, unless a river already runs at least half that far.
            int farthest = -1;
            for (int i = 0; i < n; i++)
            {
                if (region[i] && cost[i] < float.MaxValue && (farthest < 0 || cost[i] > cost[farthest])) farthest = i;
            }

            float reached = painted.Count == 0 ? 0f : painted.Max(p => cost[p] < float.MaxValue ? cost[p] : 0f);
            if (farthest >= 0 && reached < cost[farthest] * 0.5f)
            {
                rivers.Add((farthest, linkRadius));
                mainStem = true;
            }

            PaintRivers(channel, region, width, height, previous, cost, root, rivers, reservoir.RiverWidthM / pixelM);

            if (heights != null && farthest >= 0)
            {
                string carved = CarveValley(reservoir, region, channel, shore, cost, cost[farthest], root, x0, y0, width, height, perDegree, heights);
                if (carved != null) warnings.Add(carved);
            }
        }

        // The drained ground: real land copied in patches from round the reservoir, or where there
        // is none to copy, the mix of kinds along its old shore.
        byte[] land = FloorQuilt.Fill(working, x0, y0, width, height, region, channel, patches)
            ?? ValleyFloorKinds(region, kinds, width, height);
        double pixelKm2 = Math.Pow(pixelM / 1000.0, 2) * Math.Cos((bounds[1] + bounds[3]) * 0.5 * Math.PI / 180.0);
        double drained = 0, river = 0;
        for (int i = 0; i < n; i++)
        {
            if (!region[i] && !channel[i]) continue;
            byte kind = channel[i] ? (byte)Cover.Water : land[i];
            if (region[i]) drained += pixelKm2;
            if (channel[i]) river += pixelKm2;
            if (kind != kinds[i]) working.Set(x0 + i % width, y0 + i / width, kind);
        }

        // The links across dams, which may reach a little outside the box.
        foreach (var (ax, ay, bx, by, radius) in links) PaintLink(working, x0, y0, ax, ay, bx, by, radius);

        // Big water left within LeftoverReachKm of the drained reservoir: an arm the reservoir
        // didn't reach (cut off by a causeway, say), the river below the dam, or a natural lake.
        foreach (string leftover in Leftovers(region, kinds, width, height, x0, y0, perDegree, pixelKm2)) warnings.Add(leftover);

        string expected = reservoir.AreaKm2 is { } known ? $" (about {known:#,0} when full)" : "";
        Console.WriteLine($"  {reservoir.Name} ({reservoir.Year}): {drained:#,0} square km of water{expected}, {river:#,0} of it left as river" + (mainStem ? " (main stem drawn from the far end)" : ""));
        if (grown.Count > 0)
        {
            Console.WriteLine($"    the box grew {GrowDeg}° on the {string.Join(", then ", grown)} side, to " +
                              $"[{bounds[0]:0.##}, {bounds[1]:0.##}, {bounds[2]:0.##}, {bounds[3]:0.##}]: put that in the recipe");
        }

        foreach (string warning in warnings.Distinct()) Console.WriteLine($"    {warning}");
    }

    /// <summary>
    /// "terrain eramap": a world map of everything an era changed, 20 pixels a degree (about 5 km),
    /// each pixel coloured by the kind of change most of its changed ground had, and brighter the
    /// more of it changed: blue where land became water (refilled lakes), red where water became
    /// land (drained reservoirs), magenta where towns went, green where fields became woods, scrub
    /// or wetland, yellow where fields or pasture became grass, and orange where they became bare
    /// ground (the desert corrections). Unchanged land is grey, the sea dark. Changes are drawn at
    /// least a third bright, so small ones show.
    /// </summary>
    public static int ChangeMap(string landCover, string edits, string output)
    {
        using var original = new LandCover(landCover, 256L << 20);
        using var edited = new LandCover(landCover, 256L << 20, edits);
        const int perDegree = 20;
        var canvas = new Canvas(360 * perDegree, 180 * perDegree, (22, 26, 34));
        int fileSize = original.PixelsPerDegree * LandCover.FileSpanDeg;
        int cell = original.PixelsPerDegree / perDegree;
        int cellsPerFile = LandCover.FileSpanDeg * perDegree;
        (byte, byte, byte)[] colours =
        {
            (70, 150, 255),  // land to water
            (255, 70, 60),   // water to land
            (230, 60, 230),  // towns gone
            (40, 200, 70),   // fields to woods, scrub or wetland
            (235, 225, 60),  // fields or pasture to grass
            (255, 150, 40),  // to bare ground
            (200, 200, 200), // anything else
        };
        string[] names = { "land to water", "water to land", "towns gone", "farmland to woods", "fields to grass", "to bare ground", "other" };
        var editedFiles = Directory.EnumerateFiles(edits, "*.tif").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var squares = new List<(int Column, int Row)>();
        for (int row = 0; row < 180 / LandCover.FileSpanDeg; row++)
        {
            for (int column = 0; column < 360 / LandCover.FileSpanDeg; column++)
            {
                if (original.FileNameOf(column, row) != null) squares.Add((column, row));
            }
        }

        var totals = new long[colours.Length];
        System.Threading.Tasks.Parallel.ForEach(squares, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, square =>
        {
            var (column, row) = square;
            long fx = (long)column * fileSize, fy = 180L * original.PixelsPerDegree - (row + 1L) * fileSize;
            var before = new byte[fileSize * fileSize];
            original.Read(fx, fy, fileSize, fileSize, before);
            byte[] after = before;
            string name = edited.FileNameOf(column, row);
            if (name != null && editedFiles.Contains(name))
            {
                after = new byte[fileSize * fileSize];
                edited.Read(fx, fy, fileSize, fileSize, after);
            }

            var local = new long[colours.Length];
            var counts = new int[colours.Length];
            for (int cy = 0; cy < cellsPerFile; cy++)
            {
                for (int cx = 0; cx < cellsPerFile; cx++)
                {
                    Array.Clear(counts);
                    int land = 0, changed = 0;
                    for (int y = cy * cell; y < (cy + 1) * cell; y++)
                    {
                        for (int x = cx * cell; x < (cx + 1) * cell; x++)
                        {
                            int i = y * fileSize + x;
                            byte a = before[i], b = after[i];
                            if (a < Cover.Count && a != Cover.Water) land++;
                            if (a == b) continue;
                            changed++;
                            int kind = b == Cover.Water ? 0
                                : a == Cover.Water ? 1
                                : a == Cover.Built ? 2
                                : b == Cover.Bare ? 5
                                : (a is Cover.Crop or Cover.Grass) && b is Cover.Tree or Cover.Shrub or Cover.Wetland or Cover.Mangrove ? 3
                                : a == Cover.Crop && b == Cover.Grass ? 4
                                : 6;
                            counts[kind]++;
                        }
                    }

                    int px = column * cellsPerFile + cx, py = (180 / LandCover.FileSpanDeg - 1 - row) * cellsPerFile + cy;
                    if (changed == 0)
                    {
                        if (land * 2 > cell * cell) canvas.Set(px, py, (88, 90, 94));
                        continue;
                    }

                    int top = 0;
                    for (int k = 1; k < counts.Length; k++)
                    {
                        if (counts[k] > counts[top]) top = k;
                    }

                    for (int k = 0; k < counts.Length; k++) local[k] += counts[k];
                    float strength = 0.35f + 0.65f * Math.Min(1f, changed / (float)(cell * cell) * 2f);
                    var (r, g, bl) = colours[top];
                    canvas.Set(px, py, ((byte)(88 + (r - 88) * strength), (byte)(90 + (g - 90) * strength), (byte)(94 + (bl - 94) * strength)));
                }
            }

            lock (totals)
            {
                for (int k = 0; k < totals.Length; k++) totals[k] += local[k];
            }
        });

        canvas.SavePng(output);
        double km2 = Math.Pow(111.195 / original.PixelsPerDegree, 2);
        Console.WriteLine($"map written to {output}, {360 * perDegree} x {180 * perDegree}; land cover changed (km², at the equator\x27s pixel size):");
        for (int k = 0; k < totals.Length; k++) Console.WriteLine($"  {names[k],-16} {totals[k] * km2,12:#,0}");
        return 0;
    }

    /// <summary>
    /// "terrain covermap": draws the land cover in a box, WorldCover on the left and the era's
    /// edited copy on the right, with a grid line every 0.1° (white every 0.5°), for tracing
    /// corrections against what is really there.
    /// </summary>
    public static int CoverMap(string landCover, string edits, double[] box, string output, int sideWidth = 900)
    {
        using var original = new LandCover(landCover, 256L << 20);
        using var edited = new LandCover(landCover, 256L << 20, edits);
        (byte, byte, byte)[] colours =
        {
            (30, 90, 30), (150, 140, 60), (170, 200, 90), (240, 150, 200), (220, 30, 30), (225, 215, 185),
            (250, 250, 250), (40, 90, 200), (60, 160, 170), (20, 140, 100), (200, 190, 140),
        };
        double west = box[0], south = box[1], east = box[2], north = box[3];
        int ppd = original.PixelsPerDegree;
        double degPerPixel = (east - west) / sideWidth;
        int height = (int)Math.Round((north - south) / degPerPixel);
        var canvas = new Canvas(sideWidth * 2 + 10, height, (0, 0, 0));
        var row = new byte[1];
        for (int side = 0; side < 2; side++)
        {
            var cover = side == 0 ? original : edited;
            long x0 = (long)Math.Floor((west + 180.0) * ppd);
            int span = (int)Math.Ceiling((east - west) * ppd);
            if (row.Length < span) row = new byte[span];
            for (int y = 0; y < height; y++)
            {
                double lat = north - (y + 0.5) * degPerPixel;
                long py = (long)Math.Floor((90.0 - lat) * ppd);
                cover.Read(x0, py, span, 1, row);
                for (int x = 0; x < sideWidth; x++)
                {
                    int px = Math.Min(span - 1, (int)((x + 0.5) * degPerPixel * ppd));
                    byte c = row[px];
                    canvas.Set(side * (sideWidth + 10) + x, y, c < colours.Length ? colours[c] : ((byte)0, (byte)0, (byte)0));
                }
            }

            for (double g = Math.Ceiling(west * 10) / 10; g < east; g += 0.1)
            {
                int gx = side * (sideWidth + 10) + (int)Math.Round((g - west) / degPerPixel);
                bool major = Math.Abs(g * 2 - Math.Round(g * 2)) < 1e-6;
                for (int y = 0; y < height; y++) canvas.Blend(gx, y, major ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0), major ? 0.9 : 0.5);
            }

            for (double g = Math.Ceiling(south * 10) / 10; g < north; g += 0.1)
            {
                int gy = (int)Math.Round((north - g) / degPerPixel);
                bool major = Math.Abs(g * 2 - Math.Round(g * 2)) < 1e-6;
                for (int x = 0; x < sideWidth; x++)
                    canvas.Blend(side * (sideWidth + 10) + x, gy, major ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0), major ? 0.9 : 0.5);
            }
        }

        canvas.SavePng(output);
        Console.WriteLine($"cover map of {west},{south},{east},{north} written to {output} (WorldCover left, edited right; grid every 0.1°, white every 0.5°)");
        return 0;
    }
    /// <summary>
    /// Draws the rivers through a drained valley with natural curves. Each river's path to the dam
    /// is a chain of single pixel steps, which looks jagged as it is, so it is smoothed: each point
    /// moves to a weighted average of the points along the path round it (a Gaussian about 2.5
    /// river-widths across, done twice), which takes out the stair steps but keeps the bends. The
    /// longest river is drawn first. A later one is drawn only until it meets a river already
    /// drawn, and joins it at that river's smoothed line, so rivers sharing a stretch don't come
    /// out as two lines side by side. A smoothed point that would fall outside the old reservoir
    /// stays where the path had it.
    /// </summary>
    private static void PaintRivers(bool[] channel, bool[] region, int width, int height, int[] previous, float[] cost, int root,
        List<(int From, double Radius)> rivers, double riverWidthPixels)
    {
        double sigma = Math.Max(2.5 * riverWidthPixels, 4.0);
        var drawn = new Dictionary<int, (double X, double Y)>();
        foreach (var (from, radius) in rivers.Where(r => r.From >= 0).OrderByDescending(r => cost[r.From] < float.MaxValue ? cost[r.From] : 0f))
        {
            // The raw path, up to the dam or the first pixel of a river already drawn.
            var path = new List<int>();
            int joins = -1;
            for (int at = from; at >= 0; at = previous[at])
            {
                if (drawn.ContainsKey(at))
                {
                    joins = at;
                    break;
                }

                path.Add(at);
                if (at == root) break;
            }

            if (path.Count == 0) continue;
            var xs = path.Select(p => (double)(p % width)).ToList();
            var ys = path.Select(p => (double)(p / width)).ToList();
            if (joins >= 0)
            {
                xs.Add(drawn[joins].X);
                ys.Add(drawn[joins].Y);
            }

            for (int pass = 0; pass < 2; pass++) (xs, ys) = Smooth(xs, ys, sigma);

            for (int i = 0; i < xs.Count; i++)
            {
                int px = (int)Math.Round(xs[i]), py = (int)Math.Round(ys[i]);
                bool inside = px >= 0 && py >= 0 && px < width && py < height && region[py * width + px];
                if (!inside && i < path.Count)
                {
                    xs[i] = path[i] % width;
                    ys[i] = path[i] / width;
                }

                if (i < path.Count) drawn[path[i]] = (xs[i], ys[i]);
            }

            for (int i = 0; i + 1 < xs.Count; i++) PaintSmoothSegment(channel, width, height, xs[i], ys[i], xs[i + 1], ys[i + 1], radius);
        }
    }

    /// <summary>Each point moved to the Gaussian-weighted average of the points round it along the line; the two ends stay put.</summary>
    private static (List<double>, List<double>) Smooth(List<double> xs, List<double> ys, double sigma)
    {
        int n = xs.Count, reach = (int)Math.Ceiling(sigma * 2.5);
        var outX = new List<double>(xs);
        var outY = new List<double>(ys);
        for (int i = 1; i < n - 1; i++)
        {
            // Near an end the window shrinks evenly on both sides, so the line still runs into its end.
            int r = Math.Min(reach, Math.Min(i, n - 1 - i));
            double sx = 0, sy = 0, sw = 0;
            for (int k = -r; k <= r; k++)
            {
                double w = Math.Exp(-0.5 * k * k / (sigma * sigma));
                sx += w * xs[i + k];
                sy += w * ys[i + k];
                sw += w;
            }

            outX[i] = sx / sw;
            outY[i] = sy / sw;
        }

        return (outX, outY);
    }

    /// <summary>Marks the pixels within radius of a line between two points that need not sit on pixel centres.</summary>
    private static void PaintSmoothSegment(bool[] mask, int width, int height, double ax, double ay, double bx, double by, double radius)
    {
        double length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        int steps = Math.Max(1, (int)Math.Ceiling(length * 2));
        int r = (int)Math.Ceiling(radius) + 1;
        for (int s = 0; s <= steps; s++)
        {
            double t = s / (double)steps, cx = ax + (bx - ax) * t, cy = ay + (by - ay) * t;
            int x0 = (int)Math.Floor(cx), y0 = (int)Math.Floor(cy);
            for (int y = y0 - r; y <= y0 + r; y++)
            {
                for (int x = x0 - r; x <= x0 + r; x++)
                {
                    if (x < 0 || y < 0 || x >= width || y >= height) continue;
                    double dx = x - cx, dy = y - cy;
                    if (dx * dx + dy * dy <= radius * radius + 0.25) mask[y * width + x] = true;
                }
            }
        }
    }

    /// <summary>Marks the river from a pixel back along the shortest path to the dam.</summary>
    private static void PaintPath(bool[] channel, int width, int height, int[] previous, int from, int root, double radius)
    {
        for (int at = from; at >= 0 && at != root; at = previous[at])
        {
            int next = previous[at];
            if (next < 0) break;
            PaintSegment(channel, width, height, at % width, at / width, next % width, next / width, radius);
        }
    }

    /// <summary>How far across a dam a river is joined, and how far past the box it is looked for.</summary>
    private const double LinkLookKm = 12.0, LinkBigKm2 = 20.0;

    /// <summary>
    /// Water outside the reservoir that comes within linkKm of it and is a river leaving the
    /// area (it runs on to LinkLookKm past the box) or another big body of water (a reservoir
    /// upstream): for each, the reservoir pixel nearest it (box index) and the water pixel nearest
    /// the reservoir (box coordinates, possibly outside the box). Ponds near the shore are left
    /// out, so they don't get rivers dug to them.
    /// </summary>
    private static List<(int From, (int X, int Y) To)> RiversAcrossDams(bool[] region, WorkingCover working, long x0, long y0, int width, int height, int perDegree, double linkKm)
    {
        double pixelKm = 111.195 / perDegree;
        int reach = (int)Math.Ceiling(linkKm / pixelKm), m = (int)Math.Ceiling(Math.Max(LinkLookKm, linkKm + 4) / pixelKm);
        int w = width + 2 * m, h = height + 2 * m;
        var water = new bool[w * h];
        var inRegion = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int bx = x - m, by = y - m;
                bool inBox = bx >= 0 && by >= 0 && bx < width && by < height;
                if (inBox && region[by * width + bx]) inRegion[y * w + x] = true;
                else water[y * w + x] = working.Get(x0 + bx, y0 + by) == Cover.Water;
            }
        }

        // Out from the reservoir, remembering which of its pixels each step came from.
        var distance = new int[w * h];
        var source = new int[w * h];
        Array.Fill(distance, -1);
        var queue = new Queue<int>();
        for (int i = 0; i < w * h; i++)
        {
            if (!inRegion[i]) continue;
            distance[i] = 0;
            source[i] = i;
            queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            if (distance[at] >= reach || (water[at] && distance[at] > 0)) continue;
            int x = at % w, y = at / w;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int nb = ny * w + nx;
                    if (distance[nb] >= 0) continue;
                    distance[nb] = distance[at] + 1;
                    source[nb] = source[at];
                    queue.Enqueue(nb);
                }
            }
        }

        var links = new List<(int, (int, int))>();
        var seen = new bool[w * h];
        double pixelKm2 = pixelKm * pixelKm;
        for (int start = 0; start < w * h; start++)
        {
            if (!water[start] || seen[start] || distance[start] <= 0) continue;
            int size = 0, best = start;
            bool leaves = false;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                size++;
                int x = at % w, y = at / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) leaves = true;
                if (distance[at] > 0 && (distance[best] <= 0 || distance[at] < distance[best])) best = at;
                foreach (int nb in Neighbours4(x, y, w, h))
                {
                    if (!water[nb] || seen[nb]) continue;
                    seen[nb] = true;
                    queue.Enqueue(nb);
                }
            }

            if (!leaves && size * pixelKm2 < LinkBigKm2) continue;
            int from = source[best];
            int fx = from % w - m, fy = from / w - m;
            links.Add((fy * width + fx, (best % w - m, best / w - m)));
        }

        return links;
    }

    /// <summary>Paints water in a line of discs between two points in box coordinates, which may lie outside the box.</summary>
    private static void PaintLink(WorkingCover working, long x0, long y0, int ax, int ay, int bx, int by, double radius)
    {
        int steps = Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay));
        int r = (int)Math.Ceiling(radius);
        for (int s = 0; s <= steps; s++)
        {
            double t = steps == 0 ? 0 : s / (double)steps;
            int cx = (int)Math.Round(ax + (bx - ax) * t), cy = (int)Math.Round(ay + (by - ay) * t);
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (dx * dx + dy * dy > radius * radius + 0.25) continue;
                    working.Set(x0 + cx + dx, y0 + cy + dy, Cover.Water);
                }
            }
        }
    }

    /// <summary>Where carved valleys are written, with the heights they are carved from.</summary>
    private sealed class ValleyHeights
    {
        public readonly string Folder;
        public readonly List<TiffFile> Files;
        public readonly BlockCache Cache;

        public ValleyHeights(string folder, List<TiffFile> files, BlockCache cache)
        {
            Folder = folder;
            Files = files;
            Cache = cache;
        }
    }

    /// <summary>How the floor rises from the river to the old shore: below 1 it climbs steeply near the river and flattens towards the shore.</summary>
    private const double ValleyShape = 0.6;

    /// <summary>The share of a height cell that must be old reservoir for the carved floor to be written there.</summary>
    private const double MostlyFloor = 0.75;

    /// <summary>How far below the reservoir's level the measured water may be and still count as the reservoir, in metres.</summary>
    private const float CarveBelowLevelM = 15f;

    /// <summary>
    /// The heights a drained valley had before its reservoir: the elevation data measured the
    /// water's flat surface, so the floor comes out as flat as the reservoir was. The river runs
    /// from the reservoir's level at its far end (where the river met the still water) down to the
    /// river's level just below the dam, in proportion to how far up the valley it is; across the
    /// valley, the ground climbs from the river to the old shore, at the water's level. Written,
    /// at the elevation data's own resolution, as a GeoTIFF of the box with no data outside the
    /// valley, for the height recipe to lay on top. Returns a note if the valley couldn't be
    /// carved, or how it was.
    /// </summary>
    private static string CarveValley(ReservoirEdit reservoir, bool[] region, bool[] channel, int[] shore, float[] cost, float farCost,
        int root, long x0, long y0, int width, int height, int perDegree, ValleyHeights valleys)
    {
        double west = x0 / (double)perDegree - 180.0, north = 90.0 - y0 / (double)perDegree;
        double east = west + width / (double)perDegree, south = north - height / (double)perDegree;
        HeightGrid grid = HeightGrid.Load(valleys.Files, valleys.Cache, west - 0.1, south - 0.1, east + 0.1, north + 0.1);
        double Lon(int x) => (x0 + x + 0.5) / perDegree - 180.0;
        double Lat(int y) => 90.0 - (y0 + y + 0.5) / perDegree;

        // The water level: what the elevation data says over the reservoir, its middle value.
        var surface = new List<float>();
        for (int i = 0; i < region.Length; i += 7)
        {
            if (!region[i]) continue;
            float h = grid.Sample(Lon(i % width), Lat(i / width));
            if (!float.IsNaN(h)) surface.Add(h);
        }

        if (surface.Count == 0) return "no heights over it, so its valley wasn't carved";
        surface.Sort();
        float level = surface[surface.Count / 2];

        // The river below the dam: the low ground just outside the reservoir round the dam.
        int reach = (int)Math.Ceiling(3.0 / (111.195 / perDegree));
        // Measured round the dam as given, which may be just outside the reservoir.
        int rx = (int)Math.Floor((reservoir.Dam[0] + 180.0) * perDegree - x0), ry = (int)Math.Floor((90.0 - reservoir.Dam[1]) * perDegree - y0);
        var below = new List<float>();
        for (int y = Math.Max(ry - reach, 0); y <= Math.Min(ry + reach, height - 1); y++)
        {
            for (int x = Math.Max(rx - reach, 0); x <= Math.Min(rx + reach, width - 1); x++)
            {
                if (region[y * width + x]) continue;
                float h = grid.Sample(Lon(x), Lat(y));
                if (!float.IsNaN(h)) below.Add(h);
            }
        }

        if (below.Count == 0) return "no ground found below the dam, so its valley wasn't carved";
        below.Sort();
        float downstream = Math.Min(below[below.Count / 10], level);
        if (level - downstream < 2f) return $"the ground below the dam is within 2 m of the water ({level:0} m), so its valley wasn't carved";

        // Each floor pixel takes the shore distance of the nearest bit of river: how far it is
        // from the river to the shore there.
        var channelShore = new int[region.Length];
        var queue = new Queue<int>();
        Array.Fill(channelShore, -1);
        for (int i = 0; i < region.Length; i++)
        {
            if (!region[i] || !channel[i]) continue;
            channelShore[i] = shore[i];
            queue.Enqueue(i);
        }

        if (queue.Count == 0) return "no river drawn through it, so its valley wasn't carved";
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int nb in Neighbours4(at % width, at / width, width, height))
            {
                if (!region[nb] || channelShore[nb] >= 0) continue;
                channelShore[nb] = channelShore[at];
                queue.Enqueue(nb);
            }
        }

        // Into the cells of the height grid: the carved floor where the reservoir was, averaged
        // with the elevation data's own heights for the rest of each cell along the shore.
        var sums = new double[grid.Width * grid.Height];
        var counts = new int[grid.Width * grid.Height];
        var floor = new int[grid.Width * grid.Height];
        float deepest = level;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                int cell = grid.IndexOf(Lon(x), Lat(y));
                // Only water whose measured surface is at the reservoir's level is carved. Water
                // well below it is a river the reservoir joins below the dam (the Orinoco below
                // Guri), whose real floor must not be raised to the reservoir's level.
                float measured = region[i] ? grid.Sample(Lon(x), Lat(y)) : float.NaN;
                bool carve = region[i] && !float.IsNaN(measured) && measured >= level - CarveBelowLevelM;
                if (!carve)
                {
                    float h = region[i] ? measured : grid.Sample(Lon(x), Lat(y));
                    if (float.IsNaN(h)) continue;
                    sums[cell] += h;
                    counts[cell]++;
                    continue;
                }

                float t = cost[i] < float.MaxValue && farCost > 0 ? Math.Clamp(cost[i] / farCost, 0f, 1f) : 1f;
                float river = downstream + (level - downstream) * t;
                double across = channel[i] ? 0 : Math.Clamp(shore[i] <= 0 ? 1.0 : 1.0 - (shore[i] - 1.0) / Math.Max(channelShore[i] - 1.0, 1.0), 0, 1);
                float carved = (float)(river + (level - river) * Math.Pow(across, ValleyShape));
                deepest = Math.Min(deepest, carved);
                sums[cell] += carved;
                counts[cell]++;
                floor[cell]++;
            }
        }

        var values = new float[grid.Width * grid.Height];
        // Only cells that are mostly old reservoir: a cell half on a steep valley side would lay its
        // coarse average over the finer mountain heights under it (by hundreds of metres in the
        // Three Gorges), so those are left to the other sources.
        // A cell whose own measured height in the elevation data is above the reservoir's level is
        // mostly valley side, not floor (in a gorge narrower than a cell, the Three Gorges say), so it
        // keeps its measured height rather than being pulled down to the river.
        for (int c = 0; c < values.Length; c++)
        {
            values[c] = float.NaN;
            if (counts[c] == 0 || floor[c] < MostlyFloor * counts[c]) continue;
            float own = grid.ValueAt(c);
            if (!float.IsNaN(own) && own > level + 1f) continue;
            values[c] = (float)(sums[c] / counts[c]);
        }

        // Drop lone cells with no carved neighbour (a narrow arm one cell wide, say): on their own
        // they only make pits and knobs in the valley sides.
        var lone = new List<int>();
        for (int c = 0; c < values.Length; c++)
        {
            if (float.IsNaN(values[c])) continue;
            int gx = c % grid.Width, gy = c / grid.Width, neighbours = 0;
            if (gx > 0 && !float.IsNaN(values[c - 1])) neighbours++;
            if (gx < grid.Width - 1 && !float.IsNaN(values[c + 1])) neighbours++;
            if (gy > 0 && !float.IsNaN(values[c - grid.Width])) neighbours++;
            if (gy < grid.Height - 1 && !float.IsNaN(values[c + grid.Width])) neighbours++;
            if (neighbours == 0) lone.Add(c);
        }

        foreach (int c in lone) values[c] = float.NaN;
        string slug = string.Concat(reservoir.Name.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        TiffFile.WriteFloatGeoTiff(Path.Combine(valleys.Folder, $"valley_{slug}.tif"), grid.Width, grid.Height, values, grid.West, grid.North, grid.Pixel);
        return $"valley carved from the water at {level:0} m down to the river at {downstream:0} m below the dam (deepest {deepest:0} m)";
    }

    private const double LeftoverReachKm = 2.0, LeftoverMinKm2 = 5.0;

    /// <summary>Descriptions of the bodies of water (not drained) bigger than LeftoverMinKm2 that come within LeftoverReachKm of the region.</summary>
    private static IEnumerable<string> Leftovers(bool[] region, byte[] kinds, int width, int height, long x0, long y0, int perDegree, double pixelKm2)
    {
        int reach = (int)Math.Ceiling(LeftoverReachKm / (111.195 / perDegree));
        var near = new int[region.Length];
        Array.Fill(near, -1);
        var queue = new Queue<int>();
        for (int i = 0; i < region.Length; i++)
        {
            if (!region[i]) continue;
            near[i] = 0;
            queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            if (near[at] >= reach) continue;
            foreach (int nb in Neighbours4(at % width, at / width, width, height))
            {
                if (near[nb] >= 0) continue;
                near[nb] = near[at] + 1;
                queue.Enqueue(nb);
            }
        }

        var seen = new bool[region.Length];
        var results = new List<(double Km2, string Text)>();
        for (int start = 0; start < region.Length; start++)
        {
            if (seen[start] || region[start] || kinds[start] != Cover.Water) continue;
            int size = 0;
            bool touches = false;
            long sumX = 0, sumY = 0;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                size++;
                sumX += at % width;
                sumY += at / width;
                touches |= near[at] > 0;
                foreach (int nb in Neighbours4(at % width, at / width, width, height))
                {
                    if (seen[nb] || region[nb] || kinds[nb] != Cover.Water) continue;
                    seen[nb] = true;
                    queue.Enqueue(nb);
                }
            }

            double km2 = size * pixelKm2;
            if (!touches || km2 < LeftoverMinKm2) continue;
            double lon = (x0 + sumX / (double)size + 0.5) / perDegree - 180.0, lat = 90.0 - (y0 + sumY / (double)size + 0.5) / perDegree;
            results.Add((km2, $"water left beside it: {km2:#,0} square km centred at [{lon:0.00}, {lat:0.00}]"));
        }

        return results.OrderByDescending(r => r.Km2).Take(5).Select(r => r.Text);
    }

    private static string SideOf(int at, int width, int height)
    {
        int x = at % width, y = at / width;
        return y == 0 ? "north" : y == height - 1 ? "south" : x == 0 ? "west" : "east";
    }

    /// <summary>
    /// The reservoir's pixels: all the water in the box, or the biggest body of water within reach
    /// of the dam (the dam's given place is only roughly right, and the nearest water may be a pond
    /// or the river below the dam). Water counts as joined across gaps up to bridge - 1 pixels wide,
    /// for reservoirs in canyons narrower than a pixel. Null if there is no water near the dam.
    /// </summary>
    private static bool[] FindReservoir(ReservoirEdit reservoir, byte[] kinds, int width, int height,
        long x0, long y0, int perDegree, int bridge, out int root)
    {
        int n = width * height;
        var region = new bool[n];
        root = -1;
        if (reservoir.AllWater)
        {
            for (int i = 0; i < n; i++) region[i] = kinds[i] == Cover.Water;
            return region;
        }

        int damX = (int)Math.Floor((reservoir.Dam[0] + 180.0) * perDegree - x0);
        int damY = (int)Math.Floor((90.0 - reservoir.Dam[1]) * perDegree - y0);
        int reach = (int)Math.Ceiling(DamSnapM / (111_195.0 / perDegree));
        var label = new int[n];
        int labels = 0, bestSize = 0, bestLabel = 0;
        var queue = new Queue<int>();
        for (int y = Math.Max(damY - reach, 0); y <= Math.Min(damY + reach, height - 1); y++)
        {
            for (int x = Math.Max(damX - reach, 0); x <= Math.Min(damX + reach, width - 1); x++)
            {
                int start = y * width + x;
                if (kinds[start] != Cover.Water || label[start] != 0 || (x - damX) * (x - damX) + (y - damY) * (y - damY) > reach * reach) continue;
                int id = ++labels, size = 0;
                label[start] = id;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int at = queue.Dequeue();
                    size++;
                    int ax = at % width, ay = at / width;
                    for (int dy = -bridge; dy <= bridge; dy++)
                    {
                        for (int dx = -bridge; dx <= bridge; dx++)
                        {
                            int nx = ax + dx, ny = ay + dy;
                            if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                            int nb = ny * width + nx;
                            if (label[nb] != 0 || kinds[nb] != Cover.Water) continue;
                            label[nb] = id;
                            queue.Enqueue(nb);
                        }
                    }
                }

                if (size > bestSize)
                {
                    bestSize = size;
                    bestLabel = id;
                    root = start;
                }
            }
        }

        if (root < 0) return null;
        for (int i = 0; i < n; i++) region[i] = label[i] == bestLabel;

        // The river ends at the reservoir pixel nearest the dam, not wherever the search found it.
        long nearestD = long.MaxValue;
        for (int i = 0; i < n; i++)
        {
            if (!region[i]) continue;
            long ddx = i % width - damX, ddy = i / width - damY, d = ddx * ddx + ddy * ddy;
            if (d < nearestD)
            {
                nearestD = d;
                root = i;
            }
        }

        return region;
    }

    /// <summary>Marks a line of discs of the given radius (in pixels) from one pixel to another.</summary>
    private static void PaintSegment(bool[] mask, int width, int height, int ax, int ay, int bx, int by, double radius)
    {
        int steps = Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay));
        int r = (int)Math.Ceiling(radius);
        for (int s = 0; s <= steps; s++)
        {
            double t = steps == 0 ? 0 : s / (double)steps;
            int cx = (int)Math.Round(ax + (bx - ax) * t), cy = (int)Math.Round(ay + (by - ay) * t);
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (dx * dx + dy * dy > radius * radius + 0.25 || nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    mask[ny * width + nx] = true;
                }
            }
        }
    }

    private static IEnumerable<int> Neighbours4(int x, int y, int width, int height)
    {
        if (x > 0) yield return y * width + x - 1;
        if (x < width - 1) yield return y * width + x + 1;
        if (y > 0) yield return (y - 1) * width + x;
        if (y < height - 1) yield return (y + 1) * width + x;
    }

    /// <summary>For each pixel of the region, how many steps (8 neighbours) to the nearest pixel outside it. The edge of the box is not a shore.</summary>
    private static int[] DistanceFromShore(bool[] region, int width, int height)
    {
        var distance = new int[region.Length];
        var queue = new Queue<int>();
        for (int i = 0; i < region.Length; i++)
        {
            if (!region[i]) continue;
            distance[i] = int.MaxValue;
            int x = i % width, y = i / width;
            for (int dy = -1; dy <= 1 && distance[i] != 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height || region[ny * width + nx]) continue;
                    distance[i] = 1;
                    queue.Enqueue(i);
                    break;
                }
            }
        }

        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            int x = at % width, y = at / width;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    int nb = ny * width + nx;
                    if (!region[nb] || distance[nb] <= distance[at] + 1) continue;
                    distance[nb] = distance[at] + 1;
                    queue.Enqueue(nb);
                }
            }
        }

        // A region with no shore at all inside the box: treat everything as far from it.
        for (int i = 0; i < region.Length; i++)
        {
            if (region[i] && distance[i] == int.MaxValue) distance[i] = 1000;
        }

        return distance;
    }

    /// <summary>The runs of region pixels along the edge of the box, going round it.</summary>
    private static List<List<int>> EdgeGroups(bool[] region, int width, int height)
    {
        var ring = new List<int>();
        for (int x = 0; x < width; x++) ring.Add(x);
        for (int y = 1; y < height; y++) ring.Add(y * width + width - 1);
        for (int x = width - 2; x >= 0; x--) ring.Add((height - 1) * width + x);
        for (int y = height - 2; y >= 1; y--) ring.Add(y * width);

        var groups = new List<List<int>>();
        List<int> current = null;
        foreach (int at in ring)
        {
            if (region[at])
            {
                current ??= new List<int>();
                current.Add(at);
            }
            else if (current != null)
            {
                groups.Add(current);
                current = null;
            }
        }

        if (current != null)
        {
            // Joins the first run if the ring wraps round through the corner.
            if (groups.Count > 0 && region[ring[0]] && groups[0][0] == ring[0]) groups[0].InsertRange(0, current);
            else groups.Add(current);
        }

        return groups;
    }

    /// <summary>
    /// The kinds of ground for a drained valley floor. The mix comes from the land along the old
    /// shore nearby (towns, wetland, snow and water left out, so a lakeside town or the bare strip
    /// a falling reservoir leaves does not spread over the floor), and it is laid out in patches
    /// shaped by smooth noise, so a shore that is half forest and half fields gives a floor of
    /// woods and fields in the same shares, in rounded patches of a few km. Growing each shore's
    /// own kind inwards was tried first, and gave stripes across the valley.
    /// </summary>
    private static byte[] ValleyFloorKinds(bool[] region, byte[] kinds, int width, int height)
    {
        // The share of each kind along the shore, on a coarse grid, blurred over a few km.
        int cellsX = (width + FloorCell - 1) / FloorCell, cellsY = (height + FloorCell - 1) / FloorCell;
        var shares = new float[Cover.Count][];
        for (int k = 0; k < Cover.Count; k++) shares[k] = new float[cellsX * cellsY];
        var total = new float[cellsX * cellsY];
        for (int i = 0; i < region.Length; i++)
        {
            if (region[i]) continue;
            byte k = kinds[i];
            if (k >= Cover.Count || k is Cover.Water or Cover.Built or Cover.Wetland or Cover.Snow) continue;
            int x = i % width, y = i / width;
            bool nearShore = false;
            for (int dy = -ShoreWindow; dy <= ShoreWindow && !nearShore; dy += 2)
            {
                for (int dx = -ShoreWindow; dx <= ShoreWindow; dx += 2)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx >= 0 && ny >= 0 && nx < width && ny < height && region[ny * width + nx])
                    {
                        nearShore = true;
                        break;
                    }
                }
            }

            if (!nearShore) continue;
            int cell = y / FloorCell * cellsX + x / FloorCell;
            shares[k][cell] += 1f;
            total[cell] += 1f;
        }

        // The mix along the whole shore, a little of which goes into every cell, so the middle of
        // a floor wider than the blur reaches still gets the shore's mix, and blends into it.
        var whole = shares.Select(grid => grid.Sum()).ToArray();
        float wholeTotal = whole.Sum();
        for (int pass = 0; pass < 3; pass++)
        {
            Blur(total, cellsX, cellsY, FloorBlurCells);
            foreach (float[] grid in shares) Blur(grid, cellsX, cellsY, FloorBlurCells);
        }

        if (wholeTotal > 0)
        {
            float little = total.Max() * 0.01f;
            for (int c = 0; c < total.Length; c++)
            {
                for (int k = 0; k < Cover.Count; k++) shares[k][c] += little * whole[k] / wholeTotal;
                total[c] += little;
            }
        }

        // Smooth noise over the floor, turned into an even spread from 0 to 1 by its rank.
        var floor = new List<int>();
        for (int i = 0; i < region.Length; i++)
        {
            if (region[i]) floor.Add(i);
        }

        var noise = new float[floor.Count];
        for (int j = 0; j < floor.Count; j++)
        {
            int x = floor[j] % width, y = floor[j] / width;
            // Patches of a few km with ragged edges. Nothing finer: the cover pack stores its
            // 305 m tiles only where they differ enough from the 611 m ones, and patches much
            // smaller than that tip some tiles over the limit and not their neighbours, which
            // shows as straight seams.
            noise[j] = ValueNoise(x / 48f, y / 48f, 1) + 0.5f * ValueNoise(x / 16f, y / 16f, 2);
        }

        int[] order = Enumerable.Range(0, floor.Count).ToArray();
        Array.Sort(noise.ToArray(), order);
        var even = new float[floor.Count];
        for (int rank = 0; rank < order.Length; rank++) even[order[rank]] = (rank + 0.5f) / order.Length;

        // Each floor pixel: walk through the kinds' shares until the noise is passed.
        var result = new byte[region.Length];
        Array.Fill(result, Cover.Unknown);
        Span<float> share = stackalloc float[Cover.Count];
        for (int j = 0; j < floor.Count; j++)
        {
            int i = floor[j], x = i % width, y = i / width;
            float fx = Math.Clamp((x + 0.5f) / FloorCell - 0.5f, 0, cellsX - 1), fy = Math.Clamp((y + 0.5f) / FloorCell - 0.5f, 0, cellsY - 1);
            int cx = Math.Min((int)fx, cellsX - 2 < 0 ? 0 : cellsX - 2), cy = Math.Min((int)fy, cellsY - 2 < 0 ? 0 : cellsY - 2);
            float tx = fx - cx, ty = fy - cy;
            float Sample(float[] grid)
            {
                int cx1 = Math.Min(cx + 1, cellsX - 1), cy1 = Math.Min(cy + 1, cellsY - 1);
                return (grid[cy * cellsX + cx] * (1 - tx) + grid[cy * cellsX + cx1] * tx) * (1 - ty)
                     + (grid[cy1 * cellsX + cx] * (1 - tx) + grid[cy1 * cellsX + cx1] * tx) * ty;
            }

            float sum = Sample(total);
            if (sum <= 1e-6f)
            {
                result[i] = Cover.Grass;
                continue;
            }

            float run = 0;
            byte pick = Cover.Grass;
            for (int k = 0; k < Cover.Count; k++)
            {
                share[k] = Sample(shares[k]) / sum;
                run += share[k];
                if (share[k] > 0 && even[j] <= run)
                {
                    pick = (byte)k;
                    break;
                }
            }

            result[i] = pick;
        }

        return result;
    }

    /// <summary>Pixels to a cell of the grid the shore's mix is counted on, and how far (in cells) it is blurred.</summary>
    private const int FloorCell = 8;
    private const int FloorBlurCells = 4;

    /// <summary>Smooth noise from -1 to 1 on a grid of random values one unit apart, the same every time.</summary>
    private static float ValueNoise(float x, float y, int seed)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float tx = x - x0, ty = y - y0;
        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        float a = Lattice(x0, y0, seed), b = Lattice(x0 + 1, y0, seed), c = Lattice(x0, y0 + 1, seed), d = Lattice(x0 + 1, y0 + 1, seed);
        return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
    }

    private static float Lattice(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177;
        h ^= h >> 16;
        return h / (float)uint.MaxValue * 2f - 1f;
    }

    /// <summary>Replaces each value with the mean of the (2r+1) square round it, clipped to the grid.</summary>
    private static void Blur(float[] values, int w, int h, int r)
    {
        var line = new float[Math.Max(w, h) + 1];
        for (int y = 0; y < h; y++)
        {
            line[0] = 0;
            for (int x = 0; x < w; x++) line[x + 1] = line[x] + values[y * w + x];
            for (int x = 0; x < w; x++)
            {
                int a = Math.Max(x - r, 0), b = Math.Min(x + r + 1, w);
                values[y * w + x] = (line[b] - line[a]) / (b - a);
            }
        }

        for (int x = 0; x < w; x++)
        {
            line[0] = 0;
            for (int y = 0; y < h; y++) line[y + 1] = line[y] + values[y * w + x];
            for (int y = 0; y < h; y++)
            {
                int a = Math.Max(y - r, 0), b = Math.Min(y + r + 1, h);
                values[y * w + x] = (line[b] - line[a]) / (b - a);
            }
        }
    }

    private const int ShoreWindow = 6;

    private const int ClosePixels = 2;
    private const float CloseAboveM = 10f;
    private const double HoleKm2 = 1.0;
    private const double TaperKm = 30.0;

    /// <summary>The folder inside the land cover output where each step's result is kept for --from.</summary>
    private const string StepsFolder = "steps";

    /// <summary>The steps whose results are kept, in order; farmland is the last step, so its result is the output itself.</summary>
    private static readonly string[] Steps = { "lakes", "towns" };

    /// <summary>Sets every patch of unset pixels smaller than maxPixels that does not touch the edge of the box.</summary>
    private static void FillHoles(bool[] mask, int width, int height, int maxPixels)
    {
        var seen = new bool[mask.Length];
        var patch = new List<int>();
        var queue = new Queue<int>();
        for (int start = 0; start < mask.Length; start++)
        {
            if (mask[start] || seen[start]) continue;
            patch.Clear();
            bool edge = false;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                patch.Add(at);
                int x = at % width, y = at / width;
                if (x == 0 || y == 0 || x == width - 1 || y == height - 1) edge = true;
                void Try(int nx, int ny)
                {
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) return;
                    int n = ny * width + nx;
                    if (mask[n] || seen[n]) return;
                    seen[n] = true;
                    queue.Enqueue(n);
                }

                Try(x - 1, y);
                Try(x + 1, y);
                Try(x, y - 1);
                Try(x, y + 1);
            }

            if (!edge && patch.Count <= maxPixels)
            {
                foreach (int at in patch) mask[at] = true;
            }
        }
    }

    /// <summary>Grows a mask by <paramref name="r"/> pixels in every direction (a square).</summary>
    private static bool[] Dilate(bool[] mask, int width, int height, int r) => Morph(mask, width, height, r, grow: true);

    /// <summary>Shrinks a mask by <paramref name="r"/> pixels in every direction (a square).</summary>
    private static bool[] Erode(bool[] mask, int width, int height, int r) => Morph(mask, width, height, r, grow: false);

    private static bool[] Morph(bool[] mask, int width, int height, int r, bool grow)
    {
        // Rows, then columns. Growing: set if any pixel within r is set. Shrinking: set only if
        // every pixel within r (inside the box) is set.
        var across = new bool[mask.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool value = !grow;
                for (int d = -r; d <= r; d++)
                {
                    int nx = x + d;
                    if (nx < 0 || nx >= width) continue;
                    if (mask[y * width + nx] == grow) { value = grow; break; }
                }

                across[y * width + x] = value;
            }
        }

        var result = new bool[mask.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool value = !grow;
                for (int d = -r; d <= r; d++)
                {
                    int ny = y + d;
                    if (ny < 0 || ny >= height) continue;
                    if (across[ny * width + x] == grow) { value = grow; break; }
                }

                result[y * width + x] = value;
            }
        }

        return result;
    }

    /// <summary>The WorldCover files being edited, read whole when first touched, in Cover's kinds.</summary>
    internal sealed class WorkingCover : ICoverReader
    {
        private readonly LandCover _cover;
        private readonly int _size;
        private readonly Dictionary<(int Column, int Row), byte[]> _files = new();
        private readonly HashSet<(int Column, int Row)> _changed = new();

        public int PixelsPerDegree => _cover.PixelsPerDegree;

        public WorkingCover(LandCover cover)
        {
            _cover = cover;
            _size = cover.PixelsPerDegree * LandCover.FileSpanDeg;
        }

        private (byte[] Pixels, int Index, (int, int) Key) Locate(long x, long y)
        {
            long worldWidth = 360L * PixelsPerDegree, worldHeight = 180L * PixelsPerDegree;
            x = (x % worldWidth + worldWidth) % worldWidth;
            int column = (int)(x / _size);
            int row = (int)((worldHeight - 1 - y) / _size);
            var key = (column, row);
            if (!_files.TryGetValue(key, out byte[] pixels))
            {
                pixels = new byte[_size * _size];
                _cover.Read((long)column * _size, worldHeight - (row + 1L) * _size, _size, _size, pixels);
                _files[key] = pixels;
            }

            int inX = (int)(x - (long)column * _size);
            int inY = (int)(y - (worldHeight - (row + 1L) * _size));
            return (pixels, inY * _size + inX, key);
        }

        public void Read(long x0, long y0, int width, int height, byte[] classes)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++) classes[y * width + x] = Get(x0 + x, y0 + y);
            }
        }

        public byte Get(long x, long y)
        {
            var (pixels, index, _) = Locate(x, y);
            return pixels[index];
        }

        public void Set(long x, long y, byte kind)
        {
            var (pixels, index, key) = Locate(x, y);
            pixels[index] = kind;
            _changed.Add(key);
        }

        public int Save(string folder)
        {
            foreach (var (column, row) in _changed)
            {
                byte[] kinds = _files[(column, row)];
                var codes = new byte[kinds.Length];
                for (int i = 0; i < kinds.Length; i++) codes[i] = kinds[i] < Cover.Count ? LandCover.CodeOf[kinds[i]] : (byte)0;
                int west = column * LandCover.FileSpanDeg - 180, south = row * LandCover.FileSpanDeg - 90;
                string name = _cover.FileNameOf(column, row)
                    ?? $"ESA_WorldCover_10m_2021_v200_{(south < 0 ? 'S' : 'N')}{Math.Abs(south):00}{(west < 0 ? 'W' : 'E')}{Math.Abs(west):000}_Map.tif";
                TiffFile.WriteByteGeoTiff(Path.Combine(folder, name), _size, _size, codes, west, south + LandCover.FileSpanDeg, 1.0 / PixelsPerDegree);
            }

            return _changed.Count;
        }
    }

    /// <summary>Heights over a box, read from a folder of GeoTIFFs that share one pixel size.</summary>
    private sealed class HeightGrid
    {
        public double West, North, Pixel;
        public int Width, Height;
        private float[] _values;

        public static HeightGrid Load(List<TiffFile> files, BlockCache cache, double west, double south, double east, double north)
        {
            double pixel = files[0].PixelSizeX;
            // On the files' own pixel grid, with a pixel to spare all round.
            double ox = files[0].OriginX, oy = files[0].OriginY;
            var grid = new HeightGrid { Pixel = pixel };
            grid.West = ox + (Math.Floor((west - ox) / pixel) - 1) * pixel;
            grid.North = oy - (Math.Floor((oy - north) / pixel) - 1) * pixel;
            grid.Width = (int)Math.Ceiling((east - grid.West) / pixel) + 1;
            grid.Height = (int)Math.Ceiling((grid.North - south) / pixel) + 1;
            grid._values = new float[grid.Width * grid.Height];
            Array.Fill(grid._values, float.NaN);

            foreach (TiffFile file in files)
            {
                int fx0 = (int)Math.Round((grid.West - file.OriginX) / pixel);
                int fy0 = (int)Math.Round((file.OriginY - grid.North) / pixel);
                int ax0 = Math.Max(fx0, 0), ay0 = Math.Max(fy0, 0);
                int ax1 = Math.Min(fx0 + grid.Width, file.Width), ay1 = Math.Min(fy0 + grid.Height, file.Height);
                if (ax1 <= ax0 || ay1 <= ay0) continue;
                var window = new float[(ax1 - ax0) * (ay1 - ay0)];
                file.ReadWindow(ax0, ay0, ax1 - ax0, ay1 - ay0, window, cache);
                for (int y = ay0; y < ay1; y++)
                {
                    Array.Copy(window, (y - ay0) * (ax1 - ax0), grid._values, (y - fy0) * grid.Width + (ax0 - fx0), ax1 - ax0);
                }
            }

            return grid;
        }

        /// <summary>The value stored in one cell of the grid.</summary>
        public float ValueAt(int index) => _values[index];

        public int IndexOf(double longitude, double latitude)
        {
            int x = Math.Clamp((int)Math.Floor((longitude - West) / Pixel), 0, Width - 1);
            int y = Math.Clamp((int)Math.Floor((North - latitude) / Pixel), 0, Height - 1);
            return y * Width + x;
        }

        /// <summary>The height at a place, between the four nearest pixel centres.</summary>
        public float Sample(double longitude, double latitude)
        {
            double fx = Math.Clamp((longitude - West) / Pixel - 0.5, 0, Width - 1.001);
            double fy = Math.Clamp((North - latitude) / Pixel - 0.5, 0, Height - 1.001);
            int x = (int)fx, y = (int)fy;
            float tx = (float)(fx - x), ty = (float)(fy - y);
            float a = _values[y * Width + x], b = _values[y * Width + x + 1];
            float c = _values[(y + 1) * Width + x], d = _values[(y + 1) * Width + x + 1];
            return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
        }
    }
}

/// <summary>
/// Heights from one source laid over another: where the top one has a value it wins. Used for the
/// water level of lakes refilled by "terrain era".
/// </summary>
public sealed class OverlaidElevation : IElevationSource, IDisposable
{
    private readonly IElevationSource _top, _bottom;

    public OverlaidElevation(IElevationSource top, IElevationSource bottom)
    {
        _top = top;
        _bottom = bottom;
    }

    public string Name => _bottom.Name + " + " + _top.Name;
    public double West => _bottom.West;
    public double South => _bottom.South;
    public double East => _bottom.East;
    public double North => _bottom.North;
    public int NativeLevel => _bottom.NativeLevel;
    public int NativeLevelFor(TileId tile) => _bottom.NativeLevelFor(tile);

    public void Fill(TileId tile, float[] heights)
    {
        _top.Fill(tile, heights);
        _bottom.Fill(tile, heights);
    }

    public void Dispose()
    {
        (_top as IDisposable)?.Dispose();
        (_bottom as IDisposable)?.Dispose();
    }
}
