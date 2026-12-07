using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>Artist-picked colours for the reconstructed land-cover classes. Bounds are west, south, east, north.</summary>
public sealed class AuthoredPalette
{
    public const string MaterialsFileName = "ground_materials.png";

    public sealed class Region
    {
        public string Name { get; set; }
        public double[] Bounds { get; set; }
        public double FeatherDegrees { get; set; }
        public Dictionary<string, string> Colours { get; set; } = new();
    }

    public sealed class GroundMaterial
    {
        public string Name { get; set; }
        public string Material { get; set; }
        public string Colour { get; set; }
        public double FeatherKm { get; set; } = 25;
        /// <summary>Outline vertices in longitude, latitude. The last vertex joins the first.</summary>
        public double[][] Outline { get; set; }
    }

    public sealed class DetailArea
    {
        public string Name { get; set; }
        public double[] Bounds { get; set; }
        public int Level { get; set; } = 8;
        public double FeatherKm { get; set; } = 24;
        public float Strength { get; set; } = 1.6f;
        /// <summary>The mapped natural formations where modern imagery can supply texture.</summary>
        public string[] ReferenceMaterials { get; set; } = Array.Empty<string>();
        public ReferenceExclusion[] ReferenceExclusions { get; set; } = Array.Empty<ReferenceExclusion>();

        public float Weight(double latitude, double longitude)
        {
            double eastWest = Math.Min(longitude - Bounds[0], Bounds[2] - longitude);
            double northSouth = Math.Min(latitude - Bounds[1], Bounds[3] - latitude);
            if (eastWest <= 0 || northSouth <= 0) return 0;
            double distance = 111.195 * Math.Min(northSouth, eastWest * Math.Cos(latitude * Math.PI / 180));
            float t = (float)Math.Min(distance / FeatherKm, 1);
            return t * t * (3 - 2 * t);
        }
    }

    /// <summary>A point or line of modern development to suppress in reference imagery.</summary>
    public sealed class ReferenceExclusion
    {
        public string Name { get; set; }
        /// <summary>One point for a site, several for a route, in longitude and latitude.</summary>
        public double[][] Path { get; set; }
        public double RadiusKm { get; set; }
        public double FeatherKm { get; set; }

        public float Weight(double latitude, double longitude)
        {
            double longitudeKm = 111.195 * Math.Cos(latitude * Math.PI / 180);
            double x = (Path[0][0] - longitude) * longitudeKm, y = (Path[0][1] - latitude) * 111.195;
            double distanceSquared = x * x + y * y;
            for (int i = 1; i < Path.Length; i++)
            {
                double endX = (Path[i][0] - longitude) * longitudeKm, endY = (Path[i][1] - latitude) * 111.195;
                distanceSquared = Math.Min(distanceSquared, SegmentDistanceSquared(x, y, endX, endY));
                x = endX;
                y = endY;
            }
            float t = (float)Math.Clamp((Math.Sqrt(distanceSquared) - RadiusKm) / FeatherKm, 0, 1);
            return 1 - t * t * (3 - 2 * t);
        }
    }

    public int WorldLevel { get; set; } = 5;
    public int RegionalLevel { get; set; } = 7;
    public Dictionary<string, string> Colours { get; set; } = new();
    public Region[] Regions { get; set; } = Array.Empty<Region>();
    public GroundMaterial[] GroundMaterials { get; set; } = Array.Empty<GroundMaterial>();
    public DetailArea[] DetailAreas { get; set; } = Array.Empty<DetailArea>();

    /// <summary>Areas whose bare-ground colour and detail are made from imagery without outlines (AutoColour).</summary>
    public sealed class AutoArea
    {
        public string Name { get; set; }
        public double[] Bounds { get; set; }
        public double FadeDegrees { get; set; } = 1.5;
        public int Level { get; set; } = 7;
        public float Strength { get; set; } = 1.2f;
        /// <summary>Majority window radius in colour cells (48 per degree).</summary>
        public int SmoothCells { get; set; } = 5;
        /// <summary>Soft edge between library colours, box radius in cells (applied twice).</summary>
        public int BlendCells { get; set; } = 3;
        public bool Snap { get; set; } = true;
        public bool CopyFill { get; set; } = true;
        /// <summary>Also take brightness detail from unchanged shrub and grass, not only bare ground.</summary>
        public bool VegetationDetail { get; set; } = true;
        /// <summary>False keeps the area out of the colour libraries, for a held-out check.</summary>
        public bool FitLibrary { get; set; } = true;
        /// <summary>Test only: hide the measured detail in these bounds, fill it, and report how close the fill is.</summary>
        public double[] Holdout { get; set; }
    }

    public AutoArea[] AutoAreas { get; set; } = Array.Empty<AutoArea>();
    public int LibrarySize { get; set; } = 32;
    public string AutoDebugFolder { get; set; }
    /// <summary>
    /// Under and around the automatic areas, colour the classes in AutoBaseClasses from the recipe's
    /// coarse measured colour table (about 28 km cells) instead of the palette, so an area's fine
    /// colour fades into the same imagery's coarse colour, and classes it does not measure (fields,
    /// woods) sit beside it in colours from the same imagery. The coarse colour itself fades into
    /// the palette over AutoBaseMarginDegrees outside the areas.
    /// </summary>
    public bool AutoBase { get; set; }
    /// <summary>Find the seams between satellite passes in the automatic areas and even them out before measuring.</summary>
    public bool AutoSeams { get; set; } = true;
    public double AutoBaseMarginDegrees { get; set; } = 5;
    /// <summary>Built-up land, water and snow are left out by default: their 1946 look is the palette's.</summary>
    public string[] AutoBaseClasses { get; set; } = { "tree", "shrub", "grass", "crop", "bare", "wetland", "mangrove", "moss" };

    [System.Text.Json.Serialization.JsonIgnore]
    internal ColourTable AutoBaseColours { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal AutoColour Auto { get; set; }

    private static bool Touches(TileId id, double[] bounds) =>
        id.West < bounds[2] && id.East > bounds[0] && id.South < bounds[3] && id.North > bounds[1];

    public bool HasDetail(TileId id) => DetailAreas.Any(area => area.ReferenceMaterials.Length > 0 && Touches(id, area.Bounds))
        || AutoAreas.Any(area => Touches(id, area.Bounds));

    public int LevelAt(TileId id)
    {
        int level = Regions.Any(r => Touches(id, r.Bounds)) ? RegionalLevel : WorldLevel;
        foreach (var area in DetailAreas)
            if (area.ReferenceMaterials.Length > 0 && Touches(id, area.Bounds)) level = Math.Max(level, area.Level);
        foreach (var area in AutoAreas)
            if (Touches(id, area.Bounds)) level = Math.Max(level, area.Level);
        return level;
    }

    private static float[] LinearRgb(string hex)
    {
        if (hex?.Length != 7 || hex[0] != '#' ||
            !int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            throw new InvalidDataException($"Expected a colour in #RRGGBB form, got '{hex}'.");
        var table = ColourTable.SrgbToLinear;
        return new[] { table[rgb >> 16], table[(rgb >> 8) & 255], table[rgb & 255] };
    }

    private void Validate()
    {
        if (WorldLevel < 3 || RegionalLevel < WorldLevel || RegionalLevel > 9)
            throw new InvalidDataException("Palette levels must satisfy 3 <= worldLevel <= regionalLevel <= 9.");
        if (Colours == null || !Cover.Names.ToHashSet().SetEquals(Colours.Keys))
            throw new InvalidDataException("The world palette needs one colour for each land-cover class.");
        if (Regions == null || Regions.Any(r => r == null)) throw new InvalidDataException("Expected a list of palette regions.");
        foreach (Region r in Regions)
        {
            var b = r.Bounds;
            if (b?.Length != 4 || b[0] < -180 || b[2] > 180 || b[1] < -90 || b[3] > 90 ||
                b[0] >= b[2] || b[1] >= b[3] || r.FeatherDegrees <= 0 ||
                2 * r.FeatherDegrees > Math.Min(b[2] - b[0], b[3] - b[1]) ||
                r.Colours == null || r.Colours.Keys.Except(Cover.Names).Any())
                throw new InvalidDataException($"Invalid bounds, feather or land-cover class in region '{r.Name}'.");
        }
        if (GroundMaterials == null) throw new InvalidDataException("Expected a list of ground materials.");
        foreach (GroundMaterial feature in GroundMaterials)
        {
            if (feature == null || feature.Material is not ("sand" or "rock") || feature.FeatherKm <= 0 ||
                feature.Outline == null || feature.Outline.Length < 3 ||
                feature.Outline.Any(point => point?.Length != 2 || Math.Abs(point[0]) > 180 || Math.Abs(point[1]) > 90) ||
                feature.Outline.Max(point => point[0]) - feature.Outline.Min(point => point[0]) >= 180)
                throw new InvalidDataException($"Invalid ground material '{feature?.Name}'. Use sand or rock and a local outline with a positive feather.");
            LinearRgb(feature.Colour);
        }
        if (DetailAreas == null) throw new InvalidDataException("Expected a list of detail areas.");
        foreach (DetailArea area in DetailAreas)
        {
            var bounds = area?.Bounds;
            if (bounds?.Length != 4 || bounds[0] < -180 || bounds[2] > 180 || bounds[1] < -90 || bounds[3] > 90 ||
                bounds[0] >= bounds[2] || bounds[1] >= bounds[3] || area.Level < WorldLevel || area.Level > AuthoredColourDetail.SourceLevel ||
                area.FeatherKm <= 0 || area.Strength <= 0 || area.Strength > 3 || area.ReferenceMaterials == null ||
                area.ReferenceMaterials.Any(name => string.IsNullOrWhiteSpace(name) || !GroundMaterials.Any(material => material.Name == name)))
                throw new InvalidDataException($"Invalid bounds, level, feather or strength in detail area '{area?.Name}'.");
            if (area.ReferenceExclusions == null || area.ReferenceExclusions.Any(exclusion =>
                exclusion?.Path == null || exclusion.Path.Length == 0 || exclusion.RadiusKm <= 0 || exclusion.FeatherKm <= 0 ||
                exclusion.Path.Any(point => point?.Length != 2 || Math.Abs(point[0]) > 180 || Math.Abs(point[1]) >= 90) ||
                exclusion.Path.Max(point => point[0]) - exclusion.Path.Min(point => point[0]) >= 180))
                throw new InvalidDataException($"Invalid modern imagery exclusion in detail area '{area.Name}'.");
        }
        if (AutoBaseMarginDegrees <= 0) throw new InvalidDataException("autoBaseMarginDegrees must be positive.");
        if (AutoBaseClasses == null || AutoBaseClasses.Any(name => Array.IndexOf(Cover.Names, name) < 0))
            throw new InvalidDataException($"autoBaseClasses must name land-cover classes: {string.Join(", ", Cover.Names)}.");
        if (AutoAreas == null || LibrarySize < 2 || LibrarySize > 255) throw new InvalidDataException("Expected a list of automatic areas and a library of 2 to 255 colours.");
        foreach (AutoArea area in AutoAreas)
        {
            var b = area?.Bounds;
            if (b?.Length != 4 || b[0] < -180 || b[2] > 180 || b[1] < -90 || b[3] > 90 || b[0] >= b[2] || b[1] >= b[3] ||
                area.FadeDegrees <= 0 || 2 * area.FadeDegrees > Math.Min(b[2] - b[0], b[3] - b[1]) ||
                area.Level < WorldLevel || area.Level > AuthoredColourDetail.SourceLevel || area.Strength < 0 || area.Strength > 3 ||
                area.SmoothCells < 0 || area.BlendCells < 0)
                throw new InvalidDataException($"Invalid automatic area '{area?.Name}'.");
        }
    }

    public void Paint(float[] grid, string kind, string materialPath)
    {
        var global = LinearRgb(Colours[kind]);
        for (int i = 0; i < grid.Length; i += 3) global.CopyTo(grid, i);
        const int cells = ColourTable.CellsPerDegree;
        foreach (Region r in Regions)
        {
            if (!r.Colours.TryGetValue(kind, out string hex)) continue;
            var local = LinearRgb(hex);
            var b = r.Bounds;
            for (int y = (int)Math.Floor((90 - b[3]) * cells); y < (int)Math.Ceiling((90 - b[1]) * cells); y++)
            {
                double lat = 90 - (y + 0.5) / cells;
                double dy = Math.Min(lat - b[1], b[3] - lat);
                for (int x = (int)Math.Floor((180 + b[0]) * cells); x < (int)Math.Ceiling((180 + b[2]) * cells); x++)
                {
                    double lon = (x + 0.5) / cells - 180;
                    double dx = Math.Min(lon - b[0], b[2] - lon);
                    float t = (float)Math.Clamp(Math.Min(dx, dy) / r.FeatherDegrees, 0, 1);
                    float weight = t * t * (3 - 2 * t);
                    int offset = (y * ColourTable.Width + x) * 3;
                    for (int c = 0; c < 3; c++) grid[offset + c] += weight * (local[c] - grid[offset + c]);
                }
            }
        }
        // The close-up colours of measured classes come from the automatic layer too, over the
        // coarse measured colour where AutoBase asks for it.
        int coverIndex = Array.IndexOf(Cover.Names, kind);
        if (AutoBaseColours != null && AutoBaseClasses.Contains(kind))
        {
            var coarse = AutoBaseColours.Grid(coverIndex);
            System.Threading.Tasks.Parallel.For(0, ColourTable.Height, y =>
            {
                double latitude = 90 - (y + 0.5) / cells;
                for (int x = 0; x < ColourTable.Width; x++)
                {
                    float weight = BaseWeight(latitude, (x + 0.5) / cells - 180);
                    if (weight <= 0) continue;
                    int offset = (y * ColourTable.Width + x) * 3;
                    for (int c = 0; c < 3; c++) grid[offset + c] += weight * (coarse[offset + c] - grid[offset + c]);
                }
            });
        }
        if (Auto != null && AutoColour.Handles(coverIndex))
            System.Threading.Tasks.Parallel.For(0, ColourTable.Height, y =>
            {
                double latitude = 90 - (y + 0.5) / cells;
                for (int x = 0; x < ColourTable.Width; x++)
                {
                    int offset = (y * ColourTable.Width + x) * 3;
                    var c = Auto.ClassColour(coverIndex, (grid[offset], grid[offset + 1], grid[offset + 2]), latitude, (x + 0.5) / cells - 180);
                    grid[offset] = c.R; grid[offset + 1] = c.G; grid[offset + 2] = c.B;
                }
            });
        if (kind == "bare" && (GroundMaterials.Length > 0 || DetailAreas.Length > 0 || Auto != null)) PaintGroundMaterials(grid, materialPath);
    }

    // 1 inside any automatic area, fading to 0 at AutoBaseMarginDegrees outside it.
    private float BaseWeight(double latitude, double longitude)
    {
        float weight = 0;
        foreach (var area in AutoAreas)
        {
            var b = area.Bounds;
            double dx = Math.Max(0, Math.Max(b[0] - longitude, longitude - b[2]));
            double dy = Math.Max(0, Math.Max(b[1] - latitude, latitude - b[3]));
            float t = (float)Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy) / AutoBaseMarginDegrees, 0, 1);
            weight = Math.Max(weight, t * t * (3 - 2 * t));
        }
        return weight;
    }

    // The same outlines colour the bare-ground atlas and select its close-up textures.
    private void PaintGroundMaterials(float[] grid, string path)
    {
        const int cells = ColourTable.CellsPerDegree;
        const int width = ColourTable.Width, height = ColourTable.Height;
        var sand = new float[width * height];
        var rock = new float[width * height];
        foreach (GroundMaterial feature in GroundMaterials)
        {
            var colour = LinearRgb(feature.Colour);
            var points = feature.Outline;
            int west = (int)Math.Floor((180 + points.Min(p => p[0])) * cells);
            int east = (int)Math.Ceiling((180 + points.Max(p => p[0])) * cells);
            int north = (int)Math.Floor((90 - points.Max(p => p[1])) * cells);
            int south = (int)Math.Ceiling((90 - points.Min(p => p[1])) * cells);
            for (int y = north; y < south; y++)
            {
                double latitude = 90 - (y + 0.5) / cells;
                for (int x = west; x < east; x++)
                {
                    double longitude = (x + 0.5) / cells - 180;
                    float weight = FeatheredOutline(points, longitude, latitude, feature.FeatherKm);
                    int index = y * width + x;
                    int offset = index * 3;
                    for (int c = 0; c < 3; c++) grid[offset + c] += weight * (colour[c] - grid[offset + c]);
                    sand[index] += weight * ((feature.Material == "sand" ? 1f : 0f) - sand[index]);
                    rock[index] += weight * ((feature.Material == "rock" ? 1f : 0f) - rock[index]);
                }
            }
        }

        // Blue: how much of the ground has close-up detail (hand-made areas or measured detail).
        // Alpha, with automatic areas only: how sure the measured coarse colour is, by class share.
        var mask = new Canvas(width, height, (0, 0, 0));
        var colourConfidence = Auto == null ? null : new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                float detail = 0;
                foreach (var area in DetailAreas)
                    if (area.ReferenceMaterials.Length > 0)
                        detail = Math.Max(detail, area.Weight(90 - (y + 0.5) / cells, (x + 0.5) / cells - 180));
                float sure = detail;
                if (Auto != null)
                {
                    // Averaged over the cell's 4 x 4 quarters, as the lookups are finer than the atlas.
                    float coverage = 0, confidence = 0;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                        {
                            double latitude = 90 - (y + (sy + 0.5) / 4) / cells, longitude = (x + (sx + 0.5) / 4) / cells - 180;
                            coverage += Auto.DetailCoverage(latitude, longitude) / 16;
                            confidence += Auto.ColourConfidence(latitude, longitude) / 16;
                        }
                    detail = Math.Max(detail, coverage);
                    sure = Math.Max(sure, confidence);
                    colourConfidence[index] = (byte)MathF.Round(255 * Math.Clamp(sure, 0, 1));
                }
                mask.Set(x, y, ((byte)MathF.Round(255 * sand[index]), (byte)MathF.Round(255 * rock[index]),
                    (byte)MathF.Round(255 * detail)));
            }
        mask.SavePng(path, colourConfidence);
    }

    internal static float FeatheredOutline(double[][] points, double lon, double lat, double featherKm)
    {
        // Project around the sample for distances in km. The origin is the sample itself.
        double longitudeKm = 111.195 * Math.Cos(lat * Math.PI / 180);
        bool inside = false;
        double distanceSquared = double.PositiveInfinity;
        var previous = points[^1];
        foreach (var next in points)
        {
            double x = (previous[0] - lon) * longitudeKm, y = (previous[1] - lat) * 111.195;
            double endX = (next[0] - lon) * longitudeKm, endY = (next[1] - lat) * 111.195;
            double dx = endX - x, dy = endY - y;
            if ((y > 0) != (endY > 0) && x - y * dx / dy > 0) inside = !inside;
            distanceSquared = Math.Min(distanceSquared, SegmentDistanceSquared(x, y, endX, endY));
            previous = next;
        }
        if (!inside) return 0;
        float t = (float)Math.Min(1, Math.Sqrt(distanceSquared) / featherKm);
        return t * t * (3 - 2 * t);
    }

    private static double SegmentDistanceSquared(double x, double y, double endX, double endY)
    {
        double dx = endX - x, dy = endY - y;
        double lengthSquared = dx * dx + dy * dy;
        double along = lengthSquared > 0 ? Math.Clamp(-(x * dx + y * dy) / lengthSquared, 0, 1) : 0;
        double px = x + along * dx, py = y + along * dy;
        return px * px + py * py;
    }

    public static int Bake(SurfaceRecipe recipe, string palettePath, string output, int threads)
    {
        if (threads < 1) throw new ArgumentException("Threads must be positive.");
        var palette = JsonSerializer.Deserialize<AuthoredPalette>(File.ReadAllText(palettePath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("Empty palette.");
        palette.Validate();
        string destination = Path.GetFullPath(output ?? Path.Combine(Path.GetDirectoryName(recipe.Resolve(recipe.ColourOutput))!, "surface-authored"));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"Choose a new folder. {destination} already exists.");

        // Publish the whole pack with one rename. Concurrent builds use distinct staging folders.
        string staging = destination + ".building-" + Guid.NewGuid().ToString("N");
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 512L << 20, recipe.Resolve(recipe.LandCoverEdits));
        if (!cover.HasEdits) throw new InvalidDataException("The 1946 land-cover overrides are missing.");
        using var fill = new LandCover(recipe.Resolve(recipe.LandCoverFill), 64L << 20);
        if (fill.PixelsPerDegree != cover.PixelsPerDegree) throw new InvalidDataException("Arctic and main cover resolutions differ.");
        var blocks = new BlockCache(256L << 20);
        using var elevation = new OverlaidElevation(
            new TiffFolderSource(recipe.Resolve(recipe.ElevationEdits), blocks, recipe.Elevation),
            new TiffFolderSource(recipe.Resolve(recipe.Elevation.Path), blocks, recipe.Elevation));

        recipe.Name = "Authored 1946 surface";
        recipe.ColourOutput = staging;
        recipe.CoverMatchHeights = null;
        recipe.MaxLevel = recipe.ColourMaxLevel = palette.DetailAreas.Select(area => area.Level)
            .Concat(palette.AutoAreas.Select(area => area.Level)).Aggregate(palette.RegionalLevel, Math.Max);
        try
        {
            Directory.CreateDirectory(staging);
            if (palette.AutoAreas.Length > 0)
            {
                if (string.IsNullOrWhiteSpace(recipe.DetailImages))
                    throw new InvalidDataException("Automatic areas need the raw colour imagery in the recipe's detailImages folder.");
                var started = DateTime.Now;
                using var modernCover = new LandCover(recipe.Resolve(recipe.LandCover), 256L << 20);
                using var raw = new TiledPicture(recipe.Resolve(recipe.DetailImages), null, new BlockCache(512L << 20));
                // The picture as the satellite surface sees it: the recipe's picture patches laid over.
                IWorldPicture picture = string.IsNullOrWhiteSpace(recipe.PictureEdits)
                    ? raw : new PatchedPicture(raw, PicturePatches.Load(recipe.Resolve(recipe.PictureEdits)));
                string debug = palette.AutoDebugFolder == null ? null : Path.GetFullPath(palette.AutoDebugFolder);
                if (palette.AutoSeams)
                {
                    // Seams between satellite passes, found and evened out without tracing (SeamEvening).
                    var seamStarted = DateTime.Now;
                    // Heights from the recipe's elevation source, so a step that follows an escarpment is kept.
                    string elevationPath = recipe.Elevation?.Path == null ? null : recipe.Resolve(recipe.Elevation.Path);
                    using var heights = elevationPath != null && Directory.Exists(elevationPath)
                        ? new TiffFolderSource(elevationPath, new BlockCache(256L << 20), recipe.Elevation) : null;
                    Func<double, double, float?> height = heights == null ? null
                        : (lon, lat) => heights.TrySample(lon, lat, out float h) ? h : null;
                    var found = SeamEvening.Find(picture, modernCover, palette.AutoAreas.Select(area => area.Bounds), AutoColour.Classes, height);
                    if (debug != null) { Directory.CreateDirectory(debug); SeamEvening.Save(Path.Combine(debug, "seams.csv"), found); }
                    var seams = found.Where(s => s.Kept).ToList();
                    if (heights == null) Console.WriteLine("Auto seams: no elevation folder, so no step is left alone as an escarpment.");
                    Console.WriteLine($"Auto seams: {found.Count} found in {(DateTime.Now - seamStarted).TotalSeconds:0} s, " +
                        $"{found.Count - seams.Count} left alone as real ground (they follow the heights or cross mountains); {seams.Count} evened, " +
                        $"{seams.Sum(s => s.Km):N0} km in all; each evened out over {SeamEvenedPicture.TaperKm:0} km either side.");
                    picture = new SeamEvenedPicture(picture, seams);
                }
                palette.Auto = new AutoColour(palette.AutoAreas, palette.LibrarySize, picture, cover, modernCover, debug);
                if (palette.AutoBase)
                {
                    if (string.IsNullOrWhiteSpace(recipe.ColourCache) || !File.Exists(recipe.Resolve(recipe.ColourCache)))
                        throw new InvalidDataException("AutoBase needs the recipe's measured colour table (colourCache). Bake the satellite surface once to make it.");
                    palette.AutoBaseColours = ColourTable.Load(recipe.Resolve(recipe.ColourCache));
                }
                Console.WriteLine($"Automatic colour ready in {(DateTime.Now - started).TotalSeconds:0} s.");
            }
            var colours = ColourTable.FromPalette(palette, Path.Combine(staging, MaterialsFileName));
            AuthoredColourDetail detail = null;
            DetailArea[] referenceAreas = palette.DetailAreas.Where(area => area.ReferenceMaterials.Length > 0).ToArray();
            if (referenceAreas.Length > 0)
            {
                using var modern = new LandCover(recipe.Resolve(recipe.LandCover), 128L << 20);
                if (string.IsNullOrWhiteSpace(recipe.DetailImages))
                    throw new InvalidDataException("Authored reference areas need the raw colour imagery in the recipe's detailImages folder.");
                using var raw = new TiledPicture(recipe.Resolve(recipe.DetailImages), null, new BlockCache(256L << 20));
                detail = new AuthoredColourDetail(raw, referenceAreas, palette.GroundMaterials, cover, modern);
            }
            new SurfaceBaker(recipe, cover, colours, elevation, null, fill, authored: palette, authoredDetail: detail).Run(threads);
            File.Copy(palettePath, Path.Combine(staging, "palette.json"));
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        return 0;
    }
}
