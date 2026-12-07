using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>Ranks level 8 pattern tiles by estimated visible gain on the timeless map.</summary>
public static class DetailSelect
{
    public const double DefaultMinimum = 0.85;
    private const int Level = 8, Grid = HeightTile.Intervals / 2, Radius = 3;
    private const double SnowReviewShare = 0.01;
    private const string Header = "level,x,y,west,south,east,north,score,bytes,snow_share,status";
    private readonly record struct Result(TileId Tile, double Score, long Bytes);
    private readonly record struct Pick(Result Result, double? SnowShare, string Status);

    public static int Run(string map, string output, double minimum, string snowSource, string previousScores, int threads)
    {
        if (!double.IsFinite(minimum) || minimum <= 0) throw new ArgumentException("--min-score must be positive.");
        if (threads < 1) throw new ArgumentException("--threads must be positive.");
        var patterns = new TerrainPackSet(ColourPackTile.Extension, ColourPackTile.PatternIndex, ColourPackTile.HasPattern);
        var colours = new TerrainPackSet(ColourPackTile.Extension, ColourPackTile.ColourIndex, ColourPackTile.HasColour);
        var cover = new TerrainPackSet(SurfaceTile.CoverExtension);
        var water = new TerrainPackSet(SurfaceTile.WaterExtension);
        string colour = Path.Combine(map, "colour");
        patterns.AddPack(colour);
        if (colours.AddPack(colour) == 0) throw new InvalidDataException("The map needs its distant colour tiles.");
        if (cover.AddPack(Path.Combine(map, "cover")) == 0 || water.AddPack(Path.Combine(map, "water")) == 0)
            throw new InvalidDataException("The map needs its baked cover and water packs.");
        byte[] atlas = PngImage.ReadRgb(Path.Combine(colour, ColourTable.AtlasFileName), out int width, out int height);
        if (width != ColourTable.AtlasWidth || height != ColourTable.AtlasHeight * Cover.Count)
            throw new InvalidDataException("The map's cover colours have the wrong size.");
        var tiles = patterns.AllTiles.Where(id => id.Level == Level).OrderBy(id => id.Parent.Y).ThenBy(id => id.Parent.X).ToArray();
        if (tiles.Length == 0) throw new InvalidDataException("The colour pack has no level 8 pattern tiles.");
        var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
        Result[] scores = previousScores == null
            ? Measure(tiles, patterns, colours, cover, water, atlas, options)
            : ReadScores(previousScores, tiles);
        var snow = snowSource == null ? null : new S2SnowSurvey(snowSource);
        if (snow != null) Console.WriteLine($"Checking the RGB source of {scores.Count(r => r.Score >= minimum)} tiles above {minimum:0.00}.");
        var picks = new Pick[scores.Length];
        Parallel.For(0, scores.Length, options, i =>
        {
            Result result = scores[i];
            if (result.Score < minimum)
            {
                picks[i] = new(result, null, "below_threshold");
                return;
            }
            double? fraction = snow?.Fraction(result.Tile);
            string status = snow == null || (fraction.HasValue && fraction <= SnowReviewShare) ? "selected" : "review_snow";
            picks[i] = new(result, fraction, status);
        });

        Pick[] ranked = picks.OrderByDescending(p => p.Result.Score).ThenBy(p => p.Result.Tile.X).ThenBy(p => p.Result.Tile.Y).ToArray();
        Pick[] selected = ranked.Where(p => p.Status == "selected").ToArray();
        Directory.CreateDirectory(output);
        Save(Path.Combine(output, "scores.csv"), ranked);
        Save(Path.Combine(output, "selected.csv"), selected);
        SaveSquares(Path.Combine(output, "covered_squares.csv"), selected);
        Console.WriteLine($"  {selected.Length} selected, {ranked.Count(p => p.Status == "review_snow")} to review for snow, {selected.Sum(p => p.Result.Bytes) / 1e6:0.0} MB selected");
        return 0;
    }

    private static Result[] Measure(TileId[] tiles, TerrainPackSet patterns, TerrainPackSet colours,
        TerrainPackSet cover, TerrainPackSet water, byte[] atlas, ParallelOptions options)
    {
        Console.WriteLine($"Measuring {tiles.Length} packed level 8 tiles against the rendered fallback.");
        var scores = new Result[tiles.Length];
        int done = 0;
        Parallel.For(0, tiles.Length, options,
            () => new Worker(patterns, colours, cover, water, atlas),
            (i, _, worker) =>
            {
                scores[i] = worker.Measure(tiles[i]);
                int counted = Interlocked.Increment(ref done);
                if (counted % 5000 == 0) Console.WriteLine($"  scored {counted} of {tiles.Length}");
                return worker;
            }, _ => { });
        return scores;
    }

    private static Result[] ReadScores(string path, TileId[] tiles)
    {
        using var reader = new StreamReader(path);
        if (reader.ReadLine() != Header) throw new InvalidDataException("--scores needs a scores.csv from detailselect.");
        var entries = new Dictionary<TileId, Result>();
        while (reader.ReadLine() is { } line)
        {
            string[] p = line.Split(',');
            if (p.Length != 11 || !int.TryParse(p[0], out int level) || !int.TryParse(p[1], out int x) || !int.TryParse(p[2], out int y)
                || !double.TryParse(p[7], CultureInfo.InvariantCulture, out double score) || !double.IsFinite(score) || score < 0
                || !long.TryParse(p[8], out long bytes) || bytes <= 0)
                throw new InvalidDataException($"Invalid detail score in {path}.");
            var id = new TileId(level, x, y);
            if (!entries.TryAdd(id, new(id, score, bytes))) throw new InvalidDataException($"Duplicate detail score for {id}.");
        }
        if (entries.Count != tiles.Length || tiles.Any(id => !entries.ContainsKey(id)))
            throw new InvalidDataException("The score list and the map contain different level 8 tiles.");
        return tiles.Select(id => entries[id]).ToArray();
    }

    private static void Save(string path, IEnumerable<Pick> results)
    {
        string Row(Pick pick)
        {
            TileId id = pick.Result.Tile;
            string snow = pick.SnowShare?.ToString("0.00000", CultureInfo.InvariantCulture) ?? "";
            return FormattableString.Invariant($"{id.Level},{id.X},{id.Y},{id.West:0.000000},{id.South:0.000000},{id.East:0.000000},{id.North:0.000000},{pick.Result.Score:0.00000},{pick.Result.Bytes},{snow},{pick.Status}");
        }
        string pending = path + ".new";
        File.WriteAllLines(pending, new[] { Header }.Concat(results.Select(Row)));
        File.Move(pending, path, overwrite: true);
    }

    private static void SaveSquares(string path, IEnumerable<Pick> picks)
    {
        var squares = new Dictionary<(int Lat, int Lon), (int Tiles, double Best)>();
        foreach (Pick pick in picks)
        {
            TileId id = pick.Result.Tile;
            for (int lat = (int)Math.Floor(id.South); lat < id.North; lat++)
            {
                for (int lon = (int)Math.Floor(id.West); lon < id.East; lon++)
                {
                    var cell = (lat, lon);
                    var previous = squares.GetValueOrDefault(cell);
                    squares[cell] = (previous.Tiles + 1, Math.Max(previous.Best, pick.Result.Score));
                }
            }
        }
        string pending = path + ".new";
        File.WriteAllLines(pending, new[] { "lat,lon,selected_tiles,best_score" }.Concat(
            squares.OrderBy(p => p.Key.Lat).ThenBy(p => p.Key.Lon).Select(p =>
                FormattableString.Invariant($"{p.Key.Lat},{p.Key.Lon},{p.Value.Tiles},{p.Value.Best:0.00000}"))));
        File.Move(pending, path, overwrite: true);
    }

    private sealed class Worker(TerrainPackSet pattern, TerrainPackSet colour, TerrainPackSet cover, TerrainPackSet water, byte[] atlas)
    {
        private readonly Dictionary<TileId, SurfaceTile> _parents = new(), _colours = new(), _covers = new(), _waters = new();
        private readonly float[] _values = new float[Grid * Grid], _sum = new float[(Grid + 1) * (Grid + 1)];

        public Result Measure(TileId id)
        {
            string path = pattern.PathOf(id);
            byte[] file = File.ReadAllBytes(path);
            byte[] part = ColourPackTile.Part(file, ColourPackTile.HasPattern);
            SurfaceTile fine = Decode(part);
            TileId parentId = Fallback(pattern, id.Parent), coverId = Fallback(cover, id, optional: true);
            TileId waterId = Fallback(water, id), colourId = Fallback(colour, id);
            SurfaceTile parent = Load(_parents, parentId, () => ReadPart(pattern, parentId, ColourPackTile.HasPattern));
            SurfaceTile ground = cover.Has(coverId) ? Load(_covers, coverId, () => cover.LoadSurface(coverId)) : null;
            SurfaceTile coast = Load(_waters, waterId, () => water.LoadSurface(waterId));
            SurfaceTile distant = null;
            const int stride = Grid + 1;
            for (int y = 0; y < Grid; y++)
            {
                double lat = id.South + (2 * y + 0.5) * id.SizeDeg / HeightTile.Intervals;
                float row = 0;
                for (int x = 0; x < Grid; x++)
                {
                    double lon = id.West + (2 * x + 0.5) * id.SizeDeg / HeightTile.Intervals;
                    float difference = 0;
                    if (BlandSurvey.SampleBytes(coast.Data, 0, waterId, lat, lon) < 127.5)
                    {
                        int kind = ground == null ? Cover.Unknown : BlandSurvey.Nearest(ground.Data, coverId, lat, lon);
                        (double R, double G, double B) rgb;
                        if (kind < Cover.Count && kind != Cover.Water)
                            rgb = BlandSurvey.AtlasColour(atlas, kind, lat, lon);
                        else
                        {
                            distant ??= Load(_colours, colourId, () => ReadPart(colour, colourId, ColourPackTile.HasColour));
                            rgb = (Distant(distant, 0, colourId, lat, lon), Distant(distant, 1, colourId, lat, lon), Distant(distant, 2, colourId, lat, lon));
                        }
                        // Average the four fine samples around the point. One isolated JPEG pixel
                        // contributes much less than a feature that persists across samples.
                        difference = (float)(Lightness(fine, id, lat, lon, rgb) - Lightness(parent, parentId, lat, lon, rgb));
                    }
                    _values[y * Grid + x] = difference;
                    row += difference;
                    _sum[(y + 1) * stride + x + 1] = _sum[y * stride + x + 1] + row;
                }
            }

            double squared = 0;
            for (int y = Radius; y < Grid - Radius; y++)
            {
                for (int x = Radius; x < Grid - Radius; x++)
                {
                    float delta = _values[y * Grid + x];
                    if (delta == 0) continue;
                    int a = (y - Radius) * stride, b = (y + Radius + 1) * stride;
                    float broad = (_sum[b + x + Radius + 1] - _sum[a + x + Radius + 1] - _sum[b + x - Radius] + _sum[a + x - Radius]) / ((2 * Radius + 1) * (2 * Radius + 1));
                    double local = delta - broad;
                    squared += local * local;
                }
            }
            return new(id, Math.Sqrt(squared) / (Grid - 2 * Radius), part.Length);
        }

        private static double Lightness(SurfaceTile detail, TileId id, double lat, double lon, (double R, double G, double B) rgb)
        {
            double linear = 0.2126 * rgb.R * BlandSurvey.SampleBytes(detail.Data, 0, id, lat, lon)
                          + 0.7152 * rgb.G * BlandSurvey.SampleBytes(detail.Data, 1, id, lat, lon)
                          + 0.0722 * rgb.B * BlandSurvey.SampleBytes(detail.Data, 2, id, lat, lon);
            return BlandSurvey.Lightness(Math.Min(linear / 128, 1));
        }

        private static double Distant(SurfaceTile tile, int channel, TileId id, double lat, double lon) =>
            ColourTable.SrgbToLinear[(int)Math.Round(BlandSurvey.SampleBytes(tile.Data, channel, id, lat, lon))];

        private static TileId Fallback(TerrainPackSet packs, TileId id, bool optional = false)
        {
            while (id.Level > 0 && !packs.Has(id)) id = id.Parent;
            if (!optional && !packs.Has(id)) throw new InvalidDataException($"No tile or fallback at {id} in {packs.Roots[0]}.");
            return id;
        }

        private static SurfaceTile ReadPart(TerrainPackSet pack, TileId id, byte half) =>
            Decode(ColourPackTile.Part(File.ReadAllBytes(pack.PathOf(id)), half));

        private static SurfaceTile Decode(byte[] bytes) => SurfaceTile.Decode(bytes, jpeg => Jpeg.Decode(jpeg, out _, out _));

        private static SurfaceTile Load(Dictionary<TileId, SurfaceTile> cache, TileId id, Func<SurfaceTile> load)
        {
            if (cache.TryGetValue(id, out SurfaceTile saved)) return saved;
            if (cache.Count >= 24) cache.Clear();
            SurfaceTile tile = load();
            cache.Add(id, tile);
            return tile;
        }
    }
}
