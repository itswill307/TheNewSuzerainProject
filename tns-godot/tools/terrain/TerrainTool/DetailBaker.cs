using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// Bakes the detail pack (.tnsr): how much the real colour of the ground, from the colour
/// picture (Blue Marble), differs from what its kinds of ground predict (ColourTable).
///
/// Each kind's colour is an average over about 30 km, so wide areas of one kind, deserts above
/// all, would otherwise come out as smooth blobs: the Sahara's dark rock plateaus, red sand seas
/// and wind streaks are all "bare". The detail is a multiplier, about 1, stored per sample and
/// applied by the game to both the distant colour and the close-up land cover, so zooming
/// still never shifts the colours.
///
/// On steep ground the multiplier fades to 1: there the picture's own shadows would show and
/// clash with the game's slope shading. Water, and snow on ground that is not snow, are left out
/// and filled in from round about.
///
/// Stored 3 channels (red, green, blue multiplier x 128) as JPEG, to DetailMaxLevel (level 6, one
/// sample every 1.2 km, about the picture's own 1.85 km).
/// </summary>
public sealed class DetailBaker
{
    private const int N = HeightTile.Samples;
    private const int Count = HeightTile.SampleCount;
    private const float Scale = 128f;

    private readonly SurfaceRecipe _recipe;
    private readonly LandCover _cover;
    private readonly byte[] _untextured;

    /// <summary>The unedited land cover, where "terrain era" edits replaced some of it; null otherwise.</summary>
    private readonly LandCover _original;

    /// <summary>Where the land of drained floors was copied from (terrain era), so their detail is copied from there too; null if none.</summary>
    private readonly PatchMap _patches;
    private readonly ColourTable _colours;
    private readonly IElevationSource _elevation;
    private readonly IWorldPicture _picture, _sharp;
    // Sentinel-2's light and dark within each kind at mid range, at DetailMaxLevel (TopLeaf).
    private readonly TiledPicture _mid;
    private readonly HashSet<(int Lat, int Lon)> _fineSquares;
    private readonly double[][] _regions;

    /// <summary>Update mode: only the regions are rebaked; tiles outside them are read from the pack.</summary>
    private readonly bool _update;
    private DecisionLog _log;
    private readonly string _output;
    private readonly ConcurrentDictionary<string, bool> _folders = new();
    private readonly long[] _tiles = new long[TileId.MaxSupportedLevel + 1];
    private readonly long[] _bytes = new long[TileId.MaxSupportedLevel + 1];

    private sealed class Built
    {
        /// <summary>Red, green, blue multipliers; null where they are all 1.</summary>
        public float[][] Planes;
        public bool Below;

        /// <summary>
        /// Finer than this place's own deepest level: built only because a tile above reaches into
        /// the fine squares, so that tile can be averaged from its children. Never stored.
        /// </summary>
        public bool Beyond;
    }

    public DetailBaker(SurfaceRecipe recipe, LandCover cover, ColourTable colours, IElevationSource elevation,
        IWorldPicture picture, double[][] regions, IWorldPicture sharp = null, HashSet<(int Lat, int Lon)> fineSquares = null,
        bool update = false, LandCover original = null, PatchMap patches = null)
    {
        _update = update && regions != null;
        _recipe = recipe;
        _cover = cover;
        _original = original;
        _patches = patches;
        _colours = colours;
        _elevation = elevation;
        _picture = picture;
        _sharp = sharp;
        _fineSquares = fineSquares;
        _regions = regions;
        _output = recipe.Resolve(recipe.DetailOutput);
        if (recipe.DetailFineUntexturedOnly)
        {
            if (string.IsNullOrWhiteSpace(recipe.DetailFineImages) || recipe.DetailFineMaxLevel <= recipe.DetailMaxLevel)
                throw new InvalidDataException("detailFineUntexturedOnly needs detailFineImages and a detailFineMaxLevel above detailMaxLevel.");
            if (string.IsNullOrWhiteSpace(recipe.DetailGroundTextures))
                throw new InvalidDataException("detailFineUntexturedOnly needs a detailGroundTextures folder.");
            string folder = recipe.Resolve(recipe.DetailGroundTextures);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Ground texture folder not found: {folder}");

            _untextured = new byte[256];
            // The renderer gets texture coverage from the standard PNGs. sizes.txt sets their scale.
            for (int kind = 0; kind < Cover.Count; kind++)
            {
                if (kind != Cover.Water && !File.Exists(Path.Combine(folder, Cover.Names[kind] + ".png")))
                    _untextured[kind] = 1;
            }
            Console.WriteLine("  finest Sentinel-2 detail on: " + string.Join(", ", Cover.Names.Where((_, kind) => _untextured[kind] != 0)));
        }
        if (!string.IsNullOrWhiteSpace(recipe.DetailMidImages))
        {
            _mid = new TiledPicture(recipe.Resolve(recipe.DetailMidImages), null, new BlockCache(1L << 30));
            Console.WriteLine($"  mid-range light and dark: {_mid.PartCount} squares, at level {recipe.DetailMaxLevel}");
        }
    }

    public void Run(int threads)
    {
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"Detail from the colour picture, to level {_recipe.DetailMaxLevel}");
        Directory.CreateDirectory(_output);
        PackIndex.Delete(_output);
        if (_update)
        {
            int removed = PackUpdate.DeleteInside(_output, SurfaceTile.DetailExtension, _regions);
            Console.WriteLine($"  update: removed {removed} old detail tiles inside the boxes");
        }

        _log = new DecisionLog(_output, _update);

        int rootLevel = Math.Min(3, _recipe.DetailMaxLevel);
        var roots = new List<TileId>();
        for (int y = 0; y < TileId.RowsAt(rootLevel); y++)
        {
            for (int x = 0; x < TileId.ColumnsAt(rootLevel); x++) roots.Add(new TileId(rootLevel, x, y));
        }

        var finished = new ConcurrentDictionary<TileId, Built>();
        int done = 0;
        Parallel.ForEach(roots, new ParallelOptions { MaxDegreeOfParallelism = threads }, root =>
        {
            finished[root] = Build(root, null);
            Console.Write($"\r  {Interlocked.Increment(ref done)}/{roots.Count} regions   ");
        });
        Console.WriteLine();

        foreach (TileId top in new[] { new TileId(0, 0, 0), new TileId(0, 1, 0) })
        {
            if (_update && !InRegion(top)) continue;
            WriteTile(top, Build(top, finished).Planes);
        }

        // After an update, pack.json describes the whole pack, not just what was written.
        var (packTiles, packBytes) = _update ? PackUpdate.Count(_output, SurfaceTile.DetailExtension) : (_tiles, _bytes);
        var info = new Dictionary<string, object>
        {
            ["format"] = 1,
            ["kind"] = "detail",
            ["name"] = _recipe.Name,
            ["tileSamples"] = N,
            ["maxLevel"] = Array.FindLastIndex(packTiles, t => t > 0),
            ["tiles"] = packTiles.Sum(),
            ["bytes"] = packBytes.Sum(),
            ["bakedUtc"] = DateTime.UtcNow.ToString("u"),
        };
        File.WriteAllText(Path.Combine(_output, "pack.json"), JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        _log.Save();
        PackIndex.Write(_output, SurfaceTile.DetailExtension);
        Console.WriteLine("  level   detail tiles        size");
        for (int level = 0; level <= Math.Max(_recipe.DetailMaxLevel, _recipe.DetailFineMaxLevel); level++)
        {
            Console.WriteLine($"  {level,5} {_tiles[level],14} {_bytes[level] / 1e6,8:0.0} MB");
        }

        Console.WriteLine($"  total {_tiles.Sum(),14} {_bytes.Sum() / 1e6,8:0.0} MB   in {timer.Elapsed.TotalMinutes:0.0} min");
        if (OverlapReport() is { } overlap) Console.WriteLine(overlap);
        Profile.Print();
    }

    private bool InRegion(TileId id) =>
        _regions == null || _regions.Any(r => id.East > r[0] && id.West < r[2] && id.North > r[1] && id.South < r[3]);

    private Built Build(TileId id, ConcurrentDictionary<TileId, Built> finished)
    {
        if (finished != null && finished.TryGetValue(id, out Built done)) return done;
        if (_update && !InRegion(id))
        {
            float[][] stored = PackUpdate.Read(_output, id, SurfaceTile.DetailExtension, out bool here);
            return new Built { Planes = stored?.Select(p => p.Select(v => v / Scale).ToArray()).ToArray(), Below = here };
        }

        bool fine =_sharp != null && _fineSquares != null && TouchesFine(id);
        int leafLevel = fine ? _recipe.DetailFineMaxLevel : _recipe.DetailMaxLevel;
        if (id.Level >= leafLevel || !InRegion(id))
        {
            // The sharper picture only in its squares, at its own depth; elsewhere the colour picture.
            float[][] planes = !InRegion(id) ? null
                : fine && id.Level > _recipe.DetailMaxLevel && !string.IsNullOrWhiteSpace(_recipe.DetailFineImages) ? FineRatio(id)
                : fine && id.Level > _recipe.DetailMaxLevel ? Leaf(id, _sharp)
                : TopLeaf(id);
            return new Built { Planes = planes, Beyond = id.Level > leafLevel };
        }

        var children = new Built[4];
        for (int i = 0; i < 4; i++) children[i] = Build(id.Child(i & 1, i >> 1), finished);
        float[][] parent = children.All(c => c.Planes == null) ? null : Shrink(children);
        // Over the finer light and dark (FineRatio), the tiles from DetailMaxLevel down are made
        // whole rather than shrunk from their children: shrinking blurred the DetailMaxLevel
        // detail, which then showed halos round the kinds of ground.
        if (parent != null && fine && id.Level >= _recipe.DetailMaxLevel && !string.IsNullOrWhiteSpace(_recipe.DetailFineImages))
        {
            parent = id.Level == _recipe.DetailMaxLevel ? CoarseLeaf(id)?.Select(p => (float[])p.Clone()).ToArray() : FineRatio(id);
            parent ??= Shrink(children);
        }
        if (_update && parent != null && !PackUpdate.Inside(id, _regions))
        {
            // Outside the boxes, keep what the pack already holds (see SurfaceBaker.KeepOutside).
            bool[] outside = PackUpdate.OutsideSamples(id, _regions);
            float[][] stored = PackUpdate.Read(_output, id, SurfaceTile.DetailExtension, out _);
            for (int p = 0; p < 3; p++)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (outside[i]) parent[p][i] = stored == null ? 1f : stored[p][i] / Scale;
                }
            }
        }

        var result = new Built { Planes = parent };
        // Over the finer light and dark, children start from this tile as stored (AncestorDetail),
        // so they are measured against it as stored: else the JPEG's own small changes kept tiles
        // that add nothing.
        bool fromStored = parent != null && fine && id.Level >= _recipe.DetailMaxLevel && !string.IsNullOrWhiteSpace(_recipe.DetailFineImages);
        float[][] up = (fromStored ? AsStored(parent) : parent)?.Select(DetailMeasure.Upsample).ToArray();

        for (int i = 0; i < 4; i++)
        {
            TileId child = id.Child(i & 1, i >> 1);
            if (!InRegion(child))
            {
                result.Below |= children[i].Below;
                continue;
            }

            if (children[i].Beyond)
            {
                if (_update) PackUpdate.DeleteIfThere(_output, child, SurfaceTile.DetailExtension);
                continue;
            }

            float[][] planes = children[i].Planes;
            if (planes != null && fromStored && _untextured != null && child.Level == _recipe.DetailFineMaxLevel)
            {
                // Keep the same parents as a full fine bake, including those kept to support
                // a child that this blend will now remove.
                result.Below |= ChangedKm2(up, planes, child) > _recipe.DetailAreaKm2;
                BlendUntextured(up, planes, child);
            }

            double changed = planes != null ? ChangedKm2(up, planes, child) : 0.0;
            bool forced = child.Level <= _recipe.FullLevel, below = children[i].Below;
            bool keep = forced || below || changed > _recipe.DetailAreaKm2;
            _log.Add(child, changed, _recipe.DetailAreaKm2, keep, below ? 'b' : forced ? 'f' : 'm');
            if (!keep)
            {
                if (_update) PackUpdate.DeleteIfThere(_output, child, SurfaceTile.DetailExtension);
                continue;
            }
            WriteTile(child, children[i].Planes);
            result.Below = true;
        }

        return result;
    }

    /// <summary>Leave only the share of finest detail that falls on untextured land.</summary>
    private void BlendUntextured(float[][] up, float[][] child, TileId id)
    {
        using var _ = Profile.Time("detail: untextured share");
        int perDegree = _cover.PixelsPerDegree;
        double step = id.SizeDeg * perDegree / HeightTile.Intervals;
        double left = (id.West + 180) * perDegree - step / 2;
        double top = (90 - id.North) * perDegree - step / 2;
        long x0 = (long)Math.Floor(left), y0 = (long)Math.Floor(top);
        int width = (int)(Math.Ceiling(left + N * step) - x0);
        int height = (int)(Math.Ceiling(top + N * step) - y0);
        var classes = new byte[width * height];
        _cover.Read(x0, y0, width, height, classes);
        left -= x0;
        top -= y0;

        int offsetX = (id.X & 1) * HeightTile.Intervals, offsetY = (id.Y & 1) * HeightTile.Intervals;
        const int fine = HeightTile.Intervals * 2 + 1;
        double footprintArea = step * step;
        for (int row = 0; row < N; row++)
        {
            // Cover rows start in the north. Detail rows start in the south.
            double north = top + (HeightTile.Intervals - row) * step, south = north + step;
            for (int column = 0; column < N; column++)
            {
                double west = left + column * step, east = west + step;
                double untextured = 0;
                for (int y = (int)north; y < south; y++)
                {
                    double overlapY = Math.Min(y + 1, south) - Math.Max(y, north);
                    for (int x = (int)west; x < east; x++)
                    {
                        double overlapX = Math.Min(x + 1, east) - Math.Max(x, west);
                        untextured += _untextured[classes[y * width + x]] * overlapX * overlapY;
                    }
                }

                float keep = (float)Math.Min(1, untextured / footprintArea);
                if (keep == 1f) continue;
                int at = row * N + column, above = (row + offsetY) * fine + column + offsetX;
                for (int p = 0; p < 3; p++)
                {
                    float parent = up[p][above];
                    child[p][at] = parent + keep * (child[p][at] - parent);
                }
            }
        }
    }

    private bool TouchesFine(TileId tile) => SquareLimitedSource.Touches(_fineSquares, tile);

    private static long FloorDiv(long a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>A square of picture pixels, each worked out from the picture and the land cover.</summary>
    private sealed class PixelBlock
    {
        public const int Size = 64;
        public const byte Unknown = 0, Known = 1, Edited = 2, EditedPatterned = 3;
        public readonly float[] R = new float[Size * Size], G = new float[Size * Size], B = new float[Size * Size];
        public readonly byte[] State = new byte[Size * Size];

        /// <summary>The most common kind of ground under each pixel (not water), or Cover.Unknown.</summary>
        public readonly byte[] Kind = new byte[Size * Size];

        /// <summary>Some of the ground under the pixel changed, but less than a quarter, so it keeps its own picture.</summary>
        public readonly bool[] Partly = new bool[Size * Size];
    }

    /// <summary>
    /// Blocks of pixels for one picture, kept for the tiles of one thread, the least recently used
    /// dropped first. Each thread builds whole regions of neighbouring tiles in turn, so the blocks
    /// a tile needs are mostly ones its neighbour just made.
    /// </summary>
    private sealed class PixelCache
    {
        private const int MaxBlocks = 2000;
        private readonly Dictionary<(long, long), LinkedListNode<((long, long) Key, PixelBlock Block)>> _blocks = new();
        private readonly LinkedList<((long, long) Key, PixelBlock Block)> _order = new();
        public readonly Dictionary<(long, long), (float R, float G, float B)> PatchMeans = new();
        public long Made, Used;

        public PixelBlock Get(long bx, long by, Func<PixelBlock> make)
        {
            Used++;
            if (_blocks.TryGetValue((bx, by), out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Block;
            }

            Made++;
            PixelBlock block = make();
            _blocks[(bx, by)] = _order.AddFirst(((bx, by), block));
            if (_blocks.Count > MaxBlocks)
            {
                var oldest = _order.Last!;
                _order.RemoveLast();
                _blocks.Remove(oldest.Value.Key);
            }

            return block;
        }
    }

    [ThreadStatic] private static Dictionary<IWorldPicture, PixelCache> _caches;
    private long _blocksMade, _blocksUsed;

    private PixelCache CacheFor(IWorldPicture picture)
    {
        _caches ??= new Dictionary<IWorldPicture, PixelCache>();
        if (!_caches.TryGetValue(picture, out PixelCache cache)) _caches[picture] = cache = new PixelCache();
        return cache;
    }

    /// <summary>The picture pixels of a window, from the pixel blocks: values, and which are known or edited.</summary>
    private sealed class Window
    {
        public float[] R, G, B;
        public bool[] Known;
        public byte[] Kinds;
        public bool[] Partly;
        public bool[] Edited, Patterned;
    }

    /// <summary>
    /// Gathers a window of pixels from the pixel blocks. Each pixel's value depends only on the
    /// pixel, so it comes from blocks worked out once and shared by every window that reaches them
    /// (PixelCache); working each pixel out again for every tile made the detail bake five times slower.
    /// </summary>
    private Window Assemble(IWorldPicture picture, long px0, long py0, int w, int h)
    {
        var win = new Window { R = new float[w * h], G = new float[w * h], B = new float[w * h], Known = new bool[w * h], Kinds = new byte[w * h] };
        PixelCache cache = CacheFor(picture);
        long bx0 = FloorDiv(px0, PixelBlock.Size), bx1 = FloorDiv(px0 + w - 1, PixelBlock.Size);
        long by0 = FloorDiv(py0, PixelBlock.Size), by1 = FloorDiv(py0 + h - 1, PixelBlock.Size);
        for (long by = by0; by <= by1; by++)
        {
            for (long bx = bx0; bx <= bx1; bx++)
            {
                PixelBlock block = cache.Get(bx, by, () =>
                {
                    using var _p = Profile.Time("detail: pixel blocks");
                    return ComputeBlock(picture, bx, by, cache);
                });
                long ox = bx * PixelBlock.Size, oy = by * PixelBlock.Size;
                long x0 = Math.Max(ox, px0), x1 = Math.Min(ox + PixelBlock.Size, px0 + w);
                long y0 = Math.Max(oy, py0), y1 = Math.Min(oy + PixelBlock.Size, py0 + h);
                for (long y = y0; y < y1; y++)
                {
                    int from = (int)((y - oy) * PixelBlock.Size + (x0 - ox)), to = (int)((y - py0) * w + (x0 - px0));
                    for (long k = 0; k < x1 - x0; k++, from++, to++)
                    {
                        win.Kinds[to] = block.Kind[from];
                        if (block.Partly[from]) (win.Partly ??= new bool[w * h])[to] = true;
                        byte state = block.State[from];
                        if (state == PixelBlock.Unknown) continue;
                        win.R[to] = block.R[from];
                        win.G[to] = block.G[from];
                        win.B[to] = block.B[from];
                        if (state == PixelBlock.Known) win.Known[to] = true;
                        else
                        {
                            (win.Edited ??= new bool[w * h])[to] = true;
                            if (state == PixelBlock.EditedPatterned) (win.Patterned ??= new bool[w * h])[to] = true;
                        }
                    }
                }
            }
        }

        return win;
    }

    /// <summary>
    /// A square of picture pixels near an era's edits, with the changed ones already given their
    /// detail (CopyChunks, BlendFromAround). Blending is an average of the land up to three blend
    /// radii away (about 60 km), so each tile used to blend a window that reached that far round
    /// it, about seven times the tile, and every pixel was blended over again for each of the six
    /// to nine tiles whose windows covered it: most of the detail bake. A block is blended once,
    /// with the same margin round it, and shared by every tile over it. The averages over the whole
    /// window (the fallback for land with little of its kind nearby) are now over the block's
    /// window instead of the tile's, so the result differs slightly from before.
    /// </summary>
    private sealed class BlendBlock
    {
        public const int Size = 512;
        public readonly float[] R = new float[Size * Size], G = new float[Size * Size], B = new float[Size * Size];
        public readonly bool[] Known = new bool[Size * Size];
    }

    /// <summary>Blended blocks for one picture, for one thread's tiles, the least recently used dropped first.</summary>
    private sealed class BlendCache
    {
        private const int MaxBlocks = 24;
        private readonly Dictionary<(long, long), LinkedListNode<((long, long) Key, BlendBlock Block)>> _blocks = new();
        private readonly LinkedList<((long, long) Key, BlendBlock Block)> _order = new();

        public BlendBlock Get(long bx, long by, Func<BlendBlock> make)
        {
            if (_blocks.TryGetValue((bx, by), out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Block;
            }

            BlendBlock block = make();
            _blocks[(bx, by)] = _order.AddFirst(((bx, by), block));
            if (_blocks.Count > MaxBlocks)
            {
                var oldest = _order.Last!;
                _order.RemoveLast();
                _blocks.Remove(oldest.Value.Key);
            }

            return block;
        }
    }

    [ThreadStatic] private static Dictionary<IWorldPicture, BlendCache> _blendCaches;

    private BlendCache BlendCacheFor(IWorldPicture picture)
    {
        _blendCaches ??= new Dictionary<IWorldPicture, BlendCache>();
        if (!_blendCaches.TryGetValue(picture, out BlendCache cache)) _blendCaches[picture] = cache = new BlendCache();
        return cache;
    }

    /// <summary>
    /// Restored forest in the colour of the untouched forest round it. Where the forest was cleared
    /// after 2004 or regrew among clearings (Rondônia), the colour of forest measured nearby is pale
    /// and yellowish, and restored forest came out 30 to 50% lighter than the untouched forest on
    /// either side; matching only its brightness made it dark olive. So each colour channel, as the
    /// game draws it (the colour of forest at the place times the detail), is scaled by the average
    /// of the untouched forest round it over the average of the restored forest round it, keeping
    /// its own light and dark. The averages are taken on a grid of 16-pixel cells aligned to the
    /// world, the restored forest's blended over about 45 km (inside every blend block's margin) and
    /// the untouched forest's over about 180 km (UntouchedForest), so blocks side by side get the
    /// same values along their join: one target for each 512-pixel block
    /// left their edges as straight lines of slightly different shade in Pará. Forest pixels where
    /// less than a quarter of the ground changed keep their own picture, and along the old fishbone
    /// roads that shows 2004's clearings, which lined up as rows of pale dots: those, and any
    /// restored pixel, are kept to at most a fifth above the untouched forest round them.
    /// </summary>
    /// <summary>
    /// Evens out the colour detail where the satellite picture, not the ground, made it uneven.
    /// The detail is split by scale (as logarithms, since it multiplies): the fine part, under about
    /// 5 km (canopy, fields, dunes), is always kept; the broad part, over about 100 km, is kept too,
    /// as the regional colour; the middle band between is where the seams between the satellite
    /// passes Blue Marble is stitched from, and its haze and smoke, show as straight-edged bands of
    /// lighter and darker forest. That band is kept in proportion to how well something independent
    /// explains it:
    /// - the terrain: ground 60 to 260 m higher or lower than the land round it, or steep across a
    ///   few km (plateaus, escarpments, volcanic fields, valleys), from the heights;
    /// - the land cover: a mix of kinds close by (forest edges, salt flats, wetlands);
    /// - a hand list of places always kept (the recipe's detailKeep), such as the Richat Structure.
    /// What none of these explains is kept by a share that depends on the kind of ground: 15% for
    /// forest, where large-scale differences are nearly all haze and seams, up to 85% for bare
    /// ground, where they are mostly real (the Sahara's plateaus and sand seas).
    /// The broad part comes from a grid of cells about 7.4 km across, aligned to the world and read
    /// from the pixel blocks over a margin round the block, so blocks side by side agree.
    /// </summary>
    private void EvenOut(IWorldPicture picture, long px0, long py0, int w, Window win)
    {
        if (!_recipe.DetailEvenOut) return;
        double perDegree = picture.PerDegree, pxKm = 111.195 / perDegree;
        int c = Math.Max(2, (int)Math.Round(7.4 / pxKm));
        const int Reach = 3;
        int extra = 3 * Reach + 2;
        long cx0 = FloorDiv(px0, c) - extra, cy0 = FloorDiv(py0, c) - extra;
        int cw = (int)(FloorDiv(px0 + w - 1, c) - FloorDiv(px0, c) + 1) + 2 * extra;
        int ch = (int)(FloorDiv(py0 + w - 1, c) - FloorDiv(py0, c) + 1) + 2 * extra;

        // The broad part: the average log detail of the known, unchanged pixels in each cell, blurred.
        var sums = new float[4][];
        for (int k = 0; k < 4; k++) sums[k] = new float[cw * ch];
        var kindCounts = new int[Cover.Count][];
        PixelCache cache = CacheFor(picture);
        long gx0 = cx0 * c, gy0 = cy0 * c, gx1 = gx0 + (long)cw * c, gy1 = gy0 + (long)ch * c;
        int step = c >= 8 ? 2 : 1;
        for (long by = FloorDiv(gy0, PixelBlock.Size); by <= FloorDiv(gy1 - 1, PixelBlock.Size); by++)
        {
            for (long bx = FloorDiv(gx0, PixelBlock.Size); bx <= FloorDiv(gx1 - 1, PixelBlock.Size); bx++)
            {
                long kbx = bx, kby = by;
                PixelBlock block = cache.Get(bx, by, () =>
                {
                    using var _p = Profile.Time("detail: pixel blocks");
                    return ComputeBlock(picture, kbx, kby, cache);
                });
                long ox = bx * PixelBlock.Size, oy = by * PixelBlock.Size;
                for (int y = 0; y < PixelBlock.Size; y += step)
                {
                    long py = oy + y;
                    if (py < gy0 || py >= gy1) continue;
                    int row = (int)(FloorDiv(py, c) - cy0) * cw;
                    for (int x = 0; x < PixelBlock.Size; x += step)
                    {
                        long px = ox + x;
                        if (px < gx0 || px >= gx1) continue;
                        int i = y * PixelBlock.Size + x;
                        int cell = row + (int)(FloorDiv(px, c) - cx0);
                        byte kind = block.Kind[i];
                        if (kind < Cover.Count)
                        {
                            kindCounts[kind] ??= new int[cw * ch];
                            kindCounts[kind][cell]++;
                        }

                        if (block.State[i] != PixelBlock.Known || block.R[i] <= 0f || block.G[i] <= 0f || block.B[i] <= 0f) continue;
                        sums[0][cell] += MathF.Log(block.R[i]);
                        sums[1][cell] += MathF.Log(block.G[i]);
                        sums[2][cell] += MathF.Log(block.B[i]);
                        sums[3][cell] += 1f;
                    }
                }
            }
        }

        for (int k = 0; k < 4; k++)
        {
            for (int pass = 0; pass < 3; pass++) BoxBlur(sums[k], cw, ch, Reach);
        }

        // What explains the middle band, cell by cell: the terrain, and a mix of kinds close by.
        var explained = new float[cw * ch];
        var heights = new float[cw * ch];
        for (int cy = 0; cy < ch; cy++)
        {
            for (int cx = 0; cx < cw; cx++)
            {
                double lat = 90.0 - (cy0 + cy + 0.5) * c / perDegree, lon = -180.0 + (cx0 + cx + 0.5) * c / perDegree;
                heights[cy * cw + cx] = HeightAt(lat, lon);
            }
        }

        var broadHeights = (float[])heights.Clone();
        for (int pass = 0; pass < 3; pass++) BoxBlur(broadHeights, cw, ch, Reach);
        for (int cy = 1; cy < ch - 1; cy++)
        {
            for (int cx = 1; cx < cw - 1; cx++)
            {
                int i = cy * cw + cx;
                float anomaly = Math.Abs(heights[i] - broadHeights[i]);
                float relief = Math.Max(Math.Abs(heights[i + 1] - heights[i - 1]), Math.Abs(heights[i + cw] - heights[i - cw])) * 0.5f;
                float terrain = Math.Clamp((Math.Max(anomaly, relief) - 60f) / 200f, 0f, 1f);
                int total = 0, most = 0;
                for (int k = 0; k < Cover.Count; k++)
                {
                    if (kindCounts[k] == null) continue;
                    total += kindCounts[k][i];
                    most = Math.Max(most, kindCounts[k][i]);
                }

                float mixed = total == 0 ? 0f : Math.Clamp((0.85f - most / (float)total) / 0.35f, 0f, 1f);
                explained[i] = Math.Max(terrain, mixed);
            }
        }

        float At(float[] grid, int i)
        {
            double fx = (px0 + i % w + 0.5) / c - 0.5 - cx0, fy = (py0 + i / w + 0.5) / c - 0.5 - cy0;
            int ix = Math.Clamp((int)Math.Floor(fx), 0, cw - 2), iy = Math.Clamp((int)Math.Floor(fy), 0, ch - 2);
            float tx = (float)Math.Clamp(fx - ix, 0, 1), ty = (float)Math.Clamp(fy - iy, 0, 1);
            return (grid[iy * cw + ix] * (1 - tx) + grid[iy * cw + ix + 1] * tx) * (1 - ty) + (grid[(iy + 1) * cw + ix] * (1 - tx) + grid[(iy + 1) * cw + ix + 1] * tx) * ty;
        }

        // The local part (under about 5 km), from the window itself, which the block's margin covers.
        int r5 = Math.Max(1, (int)Math.Round(2.5 / pxKm));
        var local = new float[4][];
        for (int k = 0; k < 4; k++) local[k] = new float[w * w];
        for (int i = 0; i < w * w; i++)
        {
            if (!win.Known[i] || win.R[i] <= 0f || win.G[i] <= 0f || win.B[i] <= 0f) continue;
            local[0][i] = MathF.Log(win.R[i]);
            local[1][i] = MathF.Log(win.G[i]);
            local[2][i] = MathF.Log(win.B[i]);
            local[3][i] = 1f;
        }

        for (int k = 0; k < 4; k++)
        {
            for (int pass = 0; pass < 3; pass++) BoxBlur(local[k], w, w, r5);
        }

        var keepPlaces = _recipe.DetailKeep ?? new List<DetailKeepPlace>();
        for (int i = 0; i < w * w; i++)
        {
            if (!win.Known[i] || local[3][i] < 1e-3f) continue;
            float broadCount = At(sums[3], i);
            if (broadCount < 1e-3f) continue;
            byte kind = win.Kinds[i];
            float keep = KeepShare(kind);
            if (keep >= 1f) continue;
            keep += (1f - keep) * At(explained, i);
            if (keepPlaces.Count > 0)
            {
                double lat = 90.0 - (py0 + i / w + 0.5) / perDegree, lon = -180.0 + (px0 + i % w + 0.5) / perDegree;
                foreach (DetailKeepPlace place in keepPlaces)
                {
                    double dx = (lon - place.Point[0]) * Math.Cos(lat * Math.PI / 180.0) * 111.195, dy = (lat - place.Point[1]) * 111.195;
                    double d = Math.Sqrt(dx * dx + dy * dy) / place.RadiusKm;
                    if (d < 1.0) keep = Math.Max(keep, (float)Math.Clamp((1.0 - d) / 0.25, 0.0, 1.0));
                }
            }

            if (keep >= 1f) continue;
            float lc = local[3][i];
            for (int p = 0; p < 3; p++)
            {
                float middle = local[p][i] / lc - At(sums[p], i) / broadCount;
                float scale = MathF.Exp((keep - 1f) * Math.Clamp(middle, -1.5f, 1.5f));
                if (p == 0) win.R[i] *= scale;
                else if (p == 1) win.G[i] *= scale;
                else win.B[i] *= scale;
            }
        }
    }

    /// <summary>How much of the unexplained middle band each kind of ground keeps (EvenOut).</summary>
    private static float KeepShare(byte kind) => kind switch
    {
        Cover.Tree => 0.4f,
        Cover.Mangrove => 0.5f,
        Cover.Wetland or Cover.Shrub or Cover.Grass or Cover.Moss => 0.65f,
        Cover.Crop => 0.8f,
        Cover.Bare => 0.9f,
        _ => 1f,
    };

    [ThreadStatic] private static Dictionary<(int X, int Y), float[]> _heightTiles;

    /// <summary>The ground height at a place, from level 6 tiles of the elevation (about 1.1 km apart), kept for the thread.</summary>
    private float HeightAt(double lat, double lon)
    {
        const int level = 6;
        _heightTiles ??= new Dictionary<(int, int), float[]>();
        double size = 180.0 / (1 << level);
        int x = Math.Clamp((int)Math.Floor((lon + 180.0) / size), 0, TileId.ColumnsAt(level) - 1);
        int y = Math.Clamp((int)Math.Floor((lat + 90.0) / size), 0, TileId.RowsAt(level) - 1);
        if (!_heightTiles.TryGetValue((x, y), out float[] samples))
        {
            if (_heightTiles.Count > 64) _heightTiles.Clear();
            samples = new float[HeightTile.SampleCount];
            Array.Fill(samples, float.NaN);
            _elevation.Fill(new TileId(level, x, y), samples);
            _heightTiles[(x, y)] = samples;
        }

        var id = new TileId(level, x, y);
        int column = Math.Clamp((int)Math.Round((lon - id.West) / size * HeightTile.Intervals), 0, HeightTile.Intervals);
        int row = Math.Clamp((int)Math.Round((lat - id.South) / size * HeightTile.Intervals), 0, HeightTile.Intervals);
        float h = samples[row * HeightTile.Samples + column];
        return float.IsNaN(h) ? 0f : Math.Max(h, 0f);
    }

    /// <summary>Pixels beyond a blend block's window that the untouched forest is measured over (about 185 km).</summary>
    private const int ForestMargin = 400;

    /// <summary>
    /// The untouched forest's colour as the game draws it, summed into grids 0-2 (count in 3) of
    /// cells of <paramref name="c"/> pixels, from the pixel blocks over the grid and ForestMargin
    /// round it, then blurred over about 180 km. The grid's own window lies inside that, so blocks
    /// side by side get the same values along their join.
    /// </summary>
    private void UntouchedForest(IWorldPicture picture, long cx0, long cy0, int cw, int ch, int c, float[][] grids)
    {
        int extra = (ForestMargin + c - 1) / c;
        long bx0 = cx0 - extra, by0 = cy0 - extra;
        int bw = cw + 2 * extra, bh = ch + 2 * extra;
        var sums = new float[4][];
        for (int k = 0; k < 4; k++) sums[k] = new float[bw * bh];
        double perDegree = picture.PerDegree;
        PixelCache cache = CacheFor(picture);
        long px0 = bx0 * c, py0 = by0 * c, px1 = px0 + (long)bw * c, py1 = py0 + (long)bh * c;
        var tableCache = new (float R, float G, float B)[bw * bh];
        var tableDone = new bool[bw * bh];
        for (long by = FloorDiv(py0, PixelBlock.Size); by <= FloorDiv(py1 - 1, PixelBlock.Size); by++)
        {
            for (long bx = FloorDiv(px0, PixelBlock.Size); bx <= FloorDiv(px1 - 1, PixelBlock.Size); bx++)
            {
                long kbx = bx, kby = by;
                PixelBlock block = cache.Get(bx, by, () =>
                {
                    using var _p = Profile.Time("detail: pixel blocks");
                    return ComputeBlock(picture, kbx, kby, cache);
                });
                long ox = bx * PixelBlock.Size, oy = by * PixelBlock.Size;
                for (int y = 0; y < PixelBlock.Size; y += 2)
                {
                    long py = oy + y;
                    if (py < py0 || py >= py1) continue;
                    int row = (int)(FloorDiv(py, c) - by0) * bw;
                    for (int x = 0; x < PixelBlock.Size; x += 2)
                    {
                        long px = ox + x;
                        if (px < px0 || px >= px1) continue;
                        int i = y * PixelBlock.Size + x;
                        if (block.Kind[i] != Cover.Tree || block.State[i] != PixelBlock.Known || block.Partly[i]) continue;
                        int cell = row + (int)(FloorDiv(px, c) - bx0);
                        if (!tableDone[cell])
                        {
                            long ccx = bx0 + cell % bw, ccy = by0 + cell / bw;
                            tableCache[cell] = _colours.Sample(Cover.Tree, 90.0 - (ccy + 0.5) * c / perDegree, -180.0 + (ccx + 0.5) * c / perDegree);
                            tableDone[cell] = true;
                        }

                        var t = tableCache[cell];
                        sums[0][cell] += t.R * block.R[i];
                        sums[1][cell] += t.G * block.G[i];
                        sums[2][cell] += t.B * block.B[i];
                        sums[3][cell] += 1f;
                    }
                }
            }
        }

        // Four times each pixel counted, as every other pixel each way was read.
        for (int k = 0; k < 4; k++)
        {
            for (int i = 0; i < sums[k].Length; i++) sums[k][i] *= 4f;
            for (int pass = 0; pass < 3; pass++) BoxBlur(sums[k], bw, bh, ForestReach);
            for (int y = 0; y < ch; y++) Array.Copy(sums[k], (y + extra) * bw + extra, grids[k], y * cw, cw);
        }
    }

    /// <summary>Cells the untouched forest is blurred over, three times (about 180 km in all).</summary>
    private const int ForestReach = 8;

    private void DarkenRestoredForest(IWorldPicture picture, long px0, long py0, int w, Window win)
    {
        const int C = 16, Reach = 2;
        double perDegree = picture.PerDegree;
        (float R, float G, float B) Table(int i)
        {
            long px = px0 + i % w, py = py0 + i / w;
            return _colours.Sample(Cover.Tree, 90.0 - (py + 0.5) / perDegree, -180.0 + (px + 0.5) / perDegree);
        }

        long cx0 = FloorDiv(px0, C), cy0 = FloorDiv(py0, C);
        int cw = (int)(FloorDiv(px0 + w - 1, C) - cx0 + 1), ch = (int)(FloorDiv(py0 + w - 1, C) - cy0 + 1);
        var grids = new float[8][];
        for (int k = 0; k < 8; k++) grids[k] = new float[cw * ch];
        // 4-6 restored forest sums, 7 its count, from the blended window, over about 45 km.
        bool any = false;
        for (int i = 0; i < w * w; i++)
        {
            if (win.Kinds[i] != Cover.Tree || !win.Known[i] || !win.Edited[i]) continue;
            var t = Table(i);
            int cell = (int)(FloorDiv(py0 + i / w, C) - cy0) * cw + (int)(FloorDiv(px0 + i % w, C) - cx0);
            grids[4][cell] += t.R * win.R[i];
            grids[5][cell] += t.G * win.G[i];
            grids[6][cell] += t.B * win.B[i];
            grids[7][cell] += 1f;
            any = true;
        }

        if (!any && win.Partly == null) return;
        for (int k = 4; k < 8; k++)
        {
            for (int pass = 0; pass < 3; pass++) BoxBlur(grids[k], cw, ch, Reach);
        }

        // 0-2 untouched forest sums, 3 its count, over about 180 km: in the middle of a big restored
        // area (Rondônia) there is no untouched forest within 45 km, and it stayed as pale as before.
        // Read straight from the pixel blocks over a wider margin (untouched pixels need no
        // blending), every other pixel, with the colour of forest taken once per cell.
        UntouchedForest(picture, cx0, cy0, cw, ch, C, grids);

        float At(float[] g, int i)
        {
            double fx = (px0 + i % w + 0.5) / C - 0.5 - cx0, fy = (py0 + i / w + 0.5) / C - 0.5 - cy0;
            int ix = Math.Clamp((int)Math.Floor(fx), 0, cw - 2), iy = Math.Clamp((int)Math.Floor(fy), 0, ch - 2);
            float tx = (float)Math.Clamp(fx - ix, 0, 1), ty = (float)Math.Clamp(fy - iy, 0, 1);
            return (g[iy * cw + ix] * (1 - tx) + g[iy * cw + ix + 1] * tx) * (1 - ty) + (g[(iy + 1) * cw + ix] * (1 - tx) + g[(iy + 1) * cw + ix + 1] * tx) * ty;
        }

        const float most = 1.2f;
        float cellArea = C * C;
        for (int i = 0; i < w * w; i++)
        {
            if (win.Kinds[i] != Cover.Tree) continue;
            bool edited = win.Edited[i], partly = win.Partly != null && win.Partly[i];
            if (!edited && !partly) continue;
            float untouched = At(grids[3], i);
            // Little untouched forest round about (under a tenth of the ground): nothing to match.
            float trust = Math.Clamp(untouched / (0.1f * cellArea), 0f, 1f);
            if (trust <= 0f) continue;
            var t = Table(i);
            if (t.R <= 0f || t.G <= 0f || t.B <= 0f) continue;
            float tr = At(grids[0], i) / untouched, tg = At(grids[1], i) / untouched, tb = At(grids[2], i) / untouched;
            float r = t.R * win.R[i], g = t.G * win.G[i], b = t.B * win.B[i];
            float restored = At(grids[7], i);
            if (edited && restored > 1e-3f)
            {
                float sr = Math.Clamp(tr / (At(grids[4], i) / restored), 0.5f, 1.5f);
                float sg = Math.Clamp(tg / (At(grids[5], i) / restored), 0.5f, 1.5f);
                float sb = Math.Clamp(tb / (At(grids[6], i) / restored), 0.5f, 1.5f);
                r *= 1f + (sr - 1f) * trust;
                g *= 1f + (sg - 1f) * trust;
                b *= 1f + (sb - 1f) * trust;
            }

            win.R[i] = Math.Min(r, tr * most) / t.R;
            win.G[i] = Math.Min(g, tg * most) / t.G;
            win.B[i] = Math.Min(b, tb * most) / t.B;
        }
    }

    private BlendBlock ComputeBlend(IWorldPicture picture, long bx, long by)
    {
        using var _p = Profile.Time("detail: blend blocks");
        int blendRadius = (int)Math.Ceiling(BlendKm / (111.195 / picture.PerDegree));
        int m = 3 + blendRadius * 3, w = BlendBlock.Size + 2 * m;
        long px0 = bx * BlendBlock.Size - m, py0 = by * BlendBlock.Size - m;
        Window win = Assemble(picture, px0, py0, w, w);
        if (win.Edited != null)
        {
            win.Patterned ??= new bool[w * w];
            using (Profile.Time("detail: copy chunks")) CopyChunks(w, w, px0, py0, blendRadius * 3, win.Known, win.Edited, win.Patterned, win.Kinds, win.R, win.G, win.B);
            using (Profile.Time("detail: blend from around")) BlendFromAround(w, w, blendRadius, win.Known, win.Edited, win.Patterned, win.Kinds, win.R, win.G, win.B);
            DarkenRestoredForest(picture, px0, py0, w, win);
        }

        using (Profile.Time("detail: even out")) EvenOut(picture, px0, py0, w, win);

        var block = new BlendBlock();
        for (int y = 0; y < BlendBlock.Size; y++)
        {
            int from = (y + m) * w + m, to = y * BlendBlock.Size;
            Array.Copy(win.R, from, block.R, to, BlendBlock.Size);
            Array.Copy(win.G, from, block.G, to, BlendBlock.Size);
            Array.Copy(win.B, from, block.B, to, BlendBlock.Size);
            Array.Copy(win.Known, from, block.Known, to, BlendBlock.Size);
        }

        return block;
    }

    /// <summary>
    /// The pixels of one block: the picture's colour against the colour its kinds of ground
    /// predict (Known), or for ground an era changed, either the pattern of the land it was copied
    /// from (EditedPatterned) or nothing, for BlendFromAround to fill (Edited). Unknown where the
    /// pixel is mostly water or snow the land cover doesn't explain.
    /// </summary>
    private PixelBlock ComputeBlock(IWorldPicture picture, long bx, long by, PixelCache cache)
    {
        var block = new PixelBlock();
        const int w = PixelBlock.Size, h = PixelBlock.Size;
        long px0 = bx * w, py0 = by * h;
        double perDegree = picture.PerDegree;
        double ratio = _cover.PixelsPerDegree / perDegree;
        long Edge(long p) => (long)Math.Floor(p * ratio + 1e-9);
        long cx0 = Edge(px0), cy0 = Edge(py0);
        int cw = (int)(Edge(px0 + w) - cx0), ch = (int)(Edge(py0 + h) - cy0);
        var classes = new byte[cw * ch];
        _cover.Read(cx0, cy0, cw, ch, classes);

        double west = -180.0 + px0 / perDegree, north = 90.0 - py0 / perDegree;
        byte[] before = null;
        if (_original != null && _cover.TouchesEdits(west - 0.01, Math.Max(north - h / perDegree - 0.01, -90), west + w / perDegree + 0.01, Math.Min(north + 0.01, 90)))
        {
            before = new byte[cw * ch];
            _original.Read(cx0, cy0, cw, ch, before);
        }

        Span<int> counts = stackalloc int[Cover.Count + 1];
        var donors = new (long Bx, long By, int Dx, int Dy, float Weight)[4];
        // Copy detail only from a picture sharp enough to hold a patch's own pattern: from the 2 km
        // picture, a patch is two pixels across, and copies from unrelated places make squares.
        bool copyDetail = _patches != null && ratio * 4 <= PatchMap.Block;
        for (int y = 0; y < h; y++)
        {
            long py = py0 + y;
            double latitude = 90.0 - (py + 0.5) / perDegree;
            int y0 = (int)(Edge(py) - cy0), y1 = (int)(Edge(py + 1) - cy0);
            for (int x = 0; x < w; x++)
            {
                long px = px0 + x;
                double longitude = -180.0 + (px + 0.5) / perDegree;
                int x0 = (int)(Edge(px) - cx0), x1 = (int)(Edge(px + 1) - cx0);
                counts.Clear();
                bool edited = false;
                int changed = 0, changedWater = 0;
                for (int yy = y0; yy < y1; yy++)
                {
                    for (int xx = x0; xx < x1; xx++)
                    {
                        byte k = classes[yy * cw + xx];
                        counts[k == Cover.Unknown ? Cover.Count : k]++;
                        if (before != null && before[yy * cw + xx] != k)
                        {
                            changed++;
                            if (k == Cover.Water || before[yy * cw + xx] == Cover.Water) changedWater++;
                        }
                    }
                }

                // A pixel counts as changed if a quarter of its ground changed, or any of it to or
                // from water. Below that, its own picture still fits: a coarse pixel with a few new
                // fields in it is mostly the forest it was. Counting any change at all left whole
                // regions of the 2 km picture (all of Rondônia, with a clearing somewhere in every
                // pixel) with no unchanged land to take texture from, and they came out flat.
                int cellPixels = (x1 - x0) * (y1 - y0);
                edited = changedWater > 0 || changed * 4 >= cellPixels;
                block.Partly[y * w + x] = !edited && changed > 0;
                int i = y * w + x;
                int dominant = -1;
                for (int c = 0; c < Cover.Count; c++)
                {
                    if (c != Cover.Water && counts[c] > 0 && (dominant < 0 || counts[c] > counts[dominant])) dominant = c;
                }

                block.Kind[i] = dominant < 0 ? Cover.Unknown : (byte)dominant;
                // Drained ground copied from nearby land reads the picture where its land came
                // from, blending the patches either side of a join (PatchMap.Donors).
                int donorCount = 0;
                if (edited)
                {
                    double worldX = (px + 0.5) * ratio, worldY = (py + 0.5) * ratio;
                    donorCount = copyDetail ? _patches.Donors(worldX, worldY, donors) : 0;
                    if (donorCount == 0)
                    {
                        block.State[i] = PixelBlock.Edited;
                        continue;
                    }
                }

                // The pictures are plain white near the North Pole: no detail there.
                float trust = SmoothStep((float)_recipe.PictureNorthLimit, (float)_recipe.PictureNorthLimit - 0.5f, (float)latitude);
                if (trust <= 0f)
                {
                    block.R[i] = block.G[i] = block.B[i] = 1f;
                    block.State[i] = PixelBlock.Known;
                    continue;
                }

                int total = (x1 - x0) * (y1 - y0), unknown = counts[Cover.Count];
                int land = total - unknown - counts[Cover.Water];
                // Pixels with much water mix in the sea's colour; leave them to the neighbours.
                if (land * 10 < total * 7) continue;

                float mr = 0, mg = 0, mb = 0;
                for (int c = 0; c < Cover.Count; c++)
                {
                    if (c == Cover.Water || counts[c] == 0) continue;
                    var colour = _colours.Sample(c, latitude, longitude);
                    float f = counts[c] / (float)land;
                    mr += f * colour.R;
                    mg += f * colour.G;
                    mb += f * colour.B;
                }

                if (donorCount > 0)
                {
                    // Only the pattern of the land copied: its light and dark against its own
                    // patch's average. How bright the floor is overall comes from the land round
                    // it (BlendFromAround). Copying the brightness too gave squares on plain
                    // ground such as a dry salt lake, where one copy was lit brighter than the next.
                    float wr = 0, wg = 0, wb = 0, weights = 0;
                    for (int d = 0; d < donorCount; d++)
                    {
                        var (pbx, pby, dx, dy, weight) = donors[d];
                        if (!picture.TryGet(px + (long)Math.Round(dx / ratio), py + (long)Math.Round(dy / ratio), out byte dr, out byte dg, out byte db)) continue;
                        if (!cache.PatchMeans.TryGetValue((pbx, pby), out var mean)) cache.PatchMeans[(pbx, pby)] = mean = PatchMean(picture, pbx, pby, dx, dy, ratio);
                        if (mean.R <= 0f) continue;
                        wr += weight * ColourTable.SrgbToLinear[dr] / mean.R;
                        wg += weight * ColourTable.SrgbToLinear[dg] / mean.G;
                        wb += weight * ColourTable.SrgbToLinear[db] / mean.B;
                        weights += weight;
                    }

                    if (weights <= 0f)
                    {
                        block.State[i] = PixelBlock.Edited;
                        continue;
                    }

                    block.State[i] = PixelBlock.EditedPatterned;
                    block.R[i] = 1f + (Math.Clamp(wr / weights, PatternLow, PatternHigh) - 1f) * trust;
                    block.G[i] = 1f + (Math.Clamp(wg / weights, PatternLow, PatternHigh) - 1f) * trust;
                    block.B[i] = 1f + (Math.Clamp(wb / weights, PatternLow, PatternHigh) - 1f) * trust;
                    continue;
                }

                if (!picture.TryGet(px, py, out byte sr, out byte sg, out byte sb)) continue;
                int high = Math.Max(sr, Math.Max(sg, sb)), low = Math.Min(sr, Math.Min(sg, sb));
                bool snowy = low > 150 && high - low < 32;
                if (snowy && counts[Cover.Snow] * 2 < land) continue;

                block.R[i] = 1f + (Ratio(ColourTable.SrgbToLinear[sr], mr) - 1f) * trust;
                block.G[i] = 1f + (Ratio(ColourTable.SrgbToLinear[sg], mg) - 1f) * trust;
                block.B[i] = 1f + (Ratio(ColourTable.SrgbToLinear[sb], mb) - 1f) * trust;
                block.State[i] = PixelBlock.Known;
            }
        }

        return block;
    }

    /// <summary>A tile of multipliers made straight from the picture and the land cover.</summary>
    private float[][] Leaf(TileId id, IWorldPicture picture)
    {
        using var _leaf = Profile.Time("detail: leaf tiles (all)");
        double pad = 3.0 / picture.PerDegree;
        if (!_cover.Covers(id.West - pad, Math.Max(id.South - pad, -90), id.East + pad, Math.Min(id.North + pad, 90))) return null;

        // The picture pixels round the tile, with a margin: a wide one near an era's edits, so the
        // average round an edited place (BlendFromAround) sees the same land from both tiles at a
        // border between them.
        double perDegree = picture.PerDegree;
        bool nearEdits = _original != null && _cover.TouchesEdits(id.West - 0.5, Math.Max(id.South - 0.5, -90), id.East + 0.5, Math.Min(id.North + 0.5, 90));
        const int margin = 3;
        int px0 = (int)Math.Floor((id.West + 180.0) * perDegree) - margin;
        int py0 = (int)Math.Floor((90.0 - id.North) * perDegree) - margin;
        int w = (int)Math.Ceiling(id.SizeDeg * perDegree) + 2 * margin + 1, h = w;

        // From the blend blocks, which are blended near an era's edits and evened out everywhere
        // (EvenOut); straight from the pixel blocks only with evening-out switched off and no edits.
        float[] r, g, b;
        bool[] known;
        if (nearEdits || _recipe.DetailEvenOut)
        {
            r = new float[w * h];
            g = new float[w * h];
            b = new float[w * h];
            known = new bool[w * h];
            BlendCache blends = BlendCacheFor(picture);
            long bx0 = FloorDiv(px0, BlendBlock.Size), bx1 = FloorDiv(px0 + w - 1, BlendBlock.Size);
            long by0 = FloorDiv(py0, BlendBlock.Size), by1 = FloorDiv(py0 + h - 1, BlendBlock.Size);
            for (long by = by0; by <= by1; by++)
            {
                for (long bx = bx0; bx <= bx1; bx++)
                {
                    BlendBlock block = blends.Get(bx, by, () => ComputeBlend(picture, bx, by));
                    long ox = bx * BlendBlock.Size, oy = by * BlendBlock.Size;
                    int x0 = (int)Math.Max(ox, px0), x1 = (int)Math.Min(ox + BlendBlock.Size, px0 + w);
                    int y0 = (int)Math.Max(oy, py0), y1 = (int)Math.Min(oy + BlendBlock.Size, py0 + h);
                    for (int y = y0; y < y1; y++)
                    {
                        int from = (int)((y - oy) * BlendBlock.Size + (x0 - ox)), to = (y - py0) * w + (x0 - px0);
                        Array.Copy(block.R, from, r, to, x1 - x0);
                        Array.Copy(block.G, from, g, to, x1 - x0);
                        Array.Copy(block.B, from, b, to, x1 - x0);
                        Array.Copy(block.Known, from, known, to, x1 - x0);
                    }
                }
            }
        }
        else
        {
            Window window = Assemble(picture, px0, py0, w, h);
            (r, g, b, known) = (window.R, window.G, window.B, window.Known);
        }

        if (Array.IndexOf(known, true) < 0) return null;
        using (Profile.Time("detail: fill unknown")) FillUnknown(w, h, known, r, g, b);
        using var _tail = Profile.Time("detail: heights and sampling");

        // Onto the tile's samples, and fade to 1 on steep ground.
        float[] heights = new float[Count];
        Array.Fill(heights, float.NaN);
        _elevation.Fill(id, heights);
        double step = id.SizeDeg / HeightTile.Intervals;
        double stepM = step * 111_195.0;
        var planes = new[] { new float[Count], new float[Count], new float[Count] };
        for (int row = 0; row < N; row++)
        {
            double latitude = id.South + row * step;
            double eastM = stepM * Math.Max(Math.Cos(latitude * Math.PI / 180.0), 0.05);
            double fy = (90.0 - latitude) * perDegree - 0.5 - py0;
            for (int column = 0; column < N; column++)
            {
                double fx = (id.West + column * step + 180.0) * perDegree - 0.5 - px0;
                int ix = Math.Clamp((int)Math.Floor(fx), 0, w - 2), iy = Math.Clamp((int)Math.Floor(fy), 0, h - 2);
                float tx = (float)Math.Clamp(fx - ix, 0, 1), ty = (float)Math.Clamp(fy - iy, 0, 1);
                float Bilinear(float[] p) =>
                    (p[iy * w + ix] * (1 - tx) + p[iy * w + ix + 1] * tx) * (1 - ty) +
                    (p[(iy + 1) * w + ix] * (1 - tx) + p[(iy + 1) * w + ix + 1] * tx) * ty;

                int at = row * N + column;
                float H(int rr, int cc) => float.IsNaN(heights[rr * N + cc]) ? 0f : Math.Max(heights[rr * N + cc], 0f);
                int c0 = Math.Max(column - 1, 0), c1 = Math.Min(column + 1, N - 1), r0 = Math.Max(row - 1, 0), r1 = Math.Min(row + 1, N - 1);
                double sx = (H(row, c1) - H(row, c0)) / ((c1 - c0) * eastM), sy = (H(r1, column) - H(r0, column)) / ((r1 - r0) * stepM);
                float steep = SmoothStep((float)_recipe.DetailSlopeStart, (float)_recipe.DetailSlopeEnd, (float)Math.Sqrt(sx * sx + sy * sy));
                planes[0][at] = Bilinear(r) + (1f - Bilinear(r)) * steep;
                planes[1][at] = Bilinear(g) + (1f - Bilinear(g)) * steep;
                planes[2][at] = Bilinear(b) + (1f - Bilinear(b)) * steep;
            }
        }

        return planes;
    }

    /// <summary>
    /// A tile below DetailMaxLevel in the fine squares with DetailFineImages: the DetailMaxLevel
    /// tile's detail, spread over this tile as the game would spread it (AncestorDetail), times the
    /// finer pictures' light and dark within each kind of ground, stored as a ratio byte (128 + 64
    /// log2 ratio; terrain s2detail). It is averaged over each sample's own ground, and fades to 1 on
    /// steep ground, where the satellite's own shadows would add to the game's slope shading, and
    /// where the pictures have nothing; there the tile is its parent's and is left out of the pack.
    ///
    /// Not Leaf at this level: the colour picture is about 1 km, so dividing it by this level's
    /// sharper kinds of ground gives a detail that undoes their edges, and the map went soft.
    /// </summary>
    private float[][] FineRatio(TileId id)
    {
        float[][] planes = AncestorDetail(id);
        if (planes == null) return null;
        ApplyRatio(id, planes, _sharp, _recipe.DetailFineSlopeStart, _recipe.DetailFineSlopeEnd, 0, overlap: FineOverlap(id));
        return planes;
    }

    /// <summary>
    /// Where the DetailMaxLevel tile above has the mid-range light and dark (TopLeaf), the part of
    /// the finer light and dark that it already shows, at this tile's samples: the finer ratio
    /// averaged over each DetailMaxLevel sample, times how much of the mid-range correction that
    /// sample has (the weight s2mid gave it, and its slope fade), read bilinearly as the game spreads the tile above.
    /// FineRatio takes it off, so the finer tiles add only what is finer than DetailMaxLevel and
    /// the light and dark between about 1 and 2 km is not counted twice. Null without a mid layer.
    /// </summary>
    private float[] FineOverlap(TileId id)
    {
        if (_mid == null) return null;
        TileId top = id;
        while (top.Level > _recipe.DetailMaxLevel) top = top.Parent;
        float[] coarse = _fineOverlap.GetOrAdd(top, t => new Lazy<float[]>(() => CoarseFineOverlap(t))).Value;
        int intervals = HeightTile.Intervals;
        double step = id.SizeDeg / intervals, topStep = top.SizeDeg / intervals;
        var result = new float[Count];
        for (int row = 0; row < N; row++)
        {
            double fy = (id.South + row * step - top.South) / topStep;
            int y0 = Math.Clamp((int)Math.Floor(fy), 0, intervals - 1);
            float ty = (float)(fy - y0);
            for (int column = 0; column < N; column++)
            {
                double fx = (id.West + column * step - top.West) / topStep;
                int x0 = Math.Clamp((int)Math.Floor(fx), 0, intervals - 1);
                float tx = (float)(fx - x0);
                int a = y0 * N + x0;
                float south = coarse[a] + (coarse[a + 1] - coarse[a]) * tx, north = coarse[a + N] + (coarse[a + N + 1] - coarse[a + N]) * tx;
                result[row * N + column] = south + (north - south) * ty;
            }
        }

        return result;
    }

    private readonly ConcurrentDictionary<TileId, Lazy<float[]>> _fineOverlap = new();

    /// <summary>FineOverlap at the samples of a DetailMaxLevel tile (log2).</summary>
    private float[] CoarseFineOverlap(TileId top)
    {
        float[] slope = Slopes(top);
        double step = top.SizeDeg / HeightTile.Intervals;
        var result = new float[Count];
        for (int row = 0; row < N; row++)
        {
            double lat = top.South + row * step;
            for (int column = 0; column < N; column++)
            {
                double lon = top.West + column * step;
                double fine = FootprintLog(_sharp, lat, lon, step, false, out double fineWeight, out _);
                if (fineWeight <= 0) continue;
                // The same share of the mid-range correction as TopLeaf uses.
                FootprintLog(_mid, lat, lon, step, true, out _, out double share);
                float keep = 1f - SmoothStep((float)_recipe.DetailMidSlopeStart, (float)_recipe.DetailMidSlopeEnd, Steepest(slope, row, column, 1));
                result[row * N + column] = (float)(fine * share * keep);
            }
        }

        return result;
    }

    // How much the finer layer's own DetailMaxLevel average moved before and after FineOverlap
    // (sums of squares of the log2 means over each DetailMaxLevel cell, and the count of cells).
    private double _overlapBefore, _overlapAfter, _overlapSize;
    private long _overlapCells;
    private readonly object _overlapLock = new();

    /// <summary>The finer layer's level-6-sized light and dark, before and after FineOverlap (RMS, log2).</summary>
    public string OverlapReport() => _overlapCells == 0 ? null : string.Format(System.Globalization.CultureInfo.InvariantCulture,
        "  finer light and dark over level {0} samples, where the mid-range layer is: {1:0.000} log2 RMS before, {2:0.000} after the overlap ({3:0.000}) is taken off ({4} samples)",
        _recipe.DetailMaxLevel, Math.Sqrt(_overlapBefore / _overlapCells), Math.Sqrt(_overlapAfter / _overlapCells), Math.Sqrt(_overlapSize / _overlapCells), _overlapCells);

    /// <summary>
    /// Leaf, and at DetailMaxLevel with DetailMidImages, times Sentinel-2's mid-range light and dark
    /// within each kind in place of the picture's (terrain s2mid). Faded on steep ground over the
    /// sample and its neighbours: a flat valley floor can lie in a mountain's shadow in the picture.
    /// </summary>
    private float[][] TopLeaf(TileId id)
    {
        float[][] planes = Leaf(id, _picture);
        if (planes != null && _mid != null && id.Level == _recipe.DetailMaxLevel)
            ApplyRatio(id, planes, _mid, _recipe.DetailMidSlopeStart, _recipe.DetailMidSlopeEnd, 1, weighted: true);
        return planes;
    }

    /// <summary>
    /// Multiplies each sample of <paramref name="planes"/> by a ratio picture (bytes 128 + 64 log2,
    /// 0 for no data): the mean of the log ratio over a square one step wide round the sample, each
    /// pixel weighted by how much of it the square covers (a whole-pixel box was 5 x 5 for 4.1
    /// pixels at level 7 and 3 x 3 for 2.1 at level 8, and lost a tenth of the contrast). No-data
    /// pixels count for nothing; 128 is a real "no change" and counts. The ratio fades to none where
    /// the steepest slope within <paramref name="reach"/> samples goes from slopeStart to slopeEnd.
    /// </summary>
    /// <param name="weighted">The picture's green is each pixel's weight (terrain s2mid); see FootprintLog.</param>
    /// <param name="overlap">Log2 to take off each sample's mean before the slope fade (FineOverlap), or null.</param>
    private void ApplyRatio(TileId id, float[][] planes, IWorldPicture ratios, double slopeStart, double slopeEnd, int reach, bool weighted = false, float[] overlap = null)
    {
        float[] slope = Slopes(id);
        double step = id.SizeDeg / HeightTile.Intervals;
        float[] before = null, after = null;
        if (overlap != null)
        {
            before = new float[Count];
            after = new float[Count];
            Array.Fill(before, float.NaN);
            Array.Fill(after, float.NaN);
        }

        for (int row = 0; row < N; row++)
        {
            for (int column = 0; column < N; column++)
            {
                double mean = FootprintLog(ratios, id.South + row * step, id.West + column * step, step, weighted, out double weight, out _);
                if (weight <= 0) continue;
                float keep = 1f - SmoothStep((float)slopeStart, (float)slopeEnd, Steepest(slope, row, column, reach));
                int at = row * N + column;
                if (overlap != null)
                {
                    before[at] = (float)(mean * keep);
                    mean -= overlap[at];
                    after[at] = (float)(mean * keep);
                }

                float ratio = (float)Math.Pow(2, mean * keep);
                for (int p = 0; p < 3; p++) planes[p][at] = Math.Clamp(planes[p][at] * ratio, 0.4f, 1.95f);
            }
        }

        if (overlap != null) CountOverlap(id, before, after, overlap);
    }

    /// <summary>
    /// For OverlapReport: the finer layer's mean over the footprint of each DetailMaxLevel sample
    /// (the samples within half a DetailMaxLevel step, those on the edge at half weight), before
    /// and after FineOverlap is taken off (log2, NaN for no value); only where the mid-range layer
    /// is, and only footprints whose samples all have a value.
    /// </summary>
    private void CountOverlap(TileId id, float[] before, float[] after, float[] overlap)
    {
        int per = 1 << (id.Level - _recipe.DetailMaxLevel);
        if (per < 2) return;
        int half = per / 2;
        double sumBefore = 0, sumAfter = 0, sumOverlap = 0; long cells = 0;
        for (int cy = per; cy + half <= HeightTile.Intervals; cy += per)
            for (int cx = per; cx + half <= HeightTile.Intervals; cx += per)
            {
                double b = 0, a = 0, o = 0, weight = 0; bool whole = true;
                for (int row = cy - half; row <= cy + half && whole; row++)
                    for (int column = cx - half; column <= cx + half; column++)
                    {
                        int at = row * N + column;
                        if (float.IsNaN(before[at]) || overlap[at] == 0) { whole = false; break; }
                        double w = (Math.Abs(row - cy) == half ? 0.5 : 1) * (Math.Abs(column - cx) == half ? 0.5 : 1);
                        b += w * before[at]; a += w * after[at]; o += w * overlap[at]; weight += w;
                    }

                if (!whole) continue;
                b /= weight; a /= weight; o /= weight;
                sumBefore += b * b; sumAfter += a * a; sumOverlap += o * o; cells++;
            }

        lock (_overlapLock) { _overlapBefore += sumBefore; _overlapAfter += sumAfter; _overlapSize += sumOverlap; _overlapCells += cells; }
    }

    /// <summary>
    /// The mean log2 of a ratio picture (bytes 128 + 64 log2, 0 for no data) over a square one
    /// sample step wide round a point, each pixel weighted by how much of it the square covers;
    /// <paramref name="weight"/> is the covered area of the pixels with data, in pixels. With
    /// <paramref name="weighted"/>, each pixel's log also counts by its green (0-255 for 0-1), over
    /// the same area, so a faded pixel pulls the mean toward no change; <paramref name="share"/>
    /// is that weight's mean over the pixels with data (1 without <paramref name="weighted"/>).
    /// </summary>
    private static double FootprintLog(IWorldPicture ratios, double lat, double lon, double step, bool weighted, out double weight, out double share)
    {
        double perDegree = ratios.PerDegree;
        double width = Math.Max(step * perDegree, 1e-6);
        double fy = (90.0 - lat) * perDegree, fx = (lon + 180.0) * perDegree;
        double logSum = 0, shareSum = 0;
        weight = 0;
        for (long y = (long)Math.Floor(fy - width / 2); y < fy + width / 2; y++)
        {
            double wy = Math.Min(y + 1, fy + width / 2) - Math.Max(y, fy - width / 2);
            if (wy <= 0) continue;
            for (long x = (long)Math.Floor(fx - width / 2); x < fx + width / 2; x++)
            {
                double wx = Math.Min(x + 1, fx + width / 2) - Math.Max(x, fx - width / 2);
                if (wx <= 0 || !ratios.TryGet(x, y, out byte r, out byte g, out _) || r == 0) continue;
                double use = weighted ? g / 255.0 : 1.0;
                logSum += wx * wy * use * (r - 128) / 64.0;
                shareSum += wx * wy * use;
                weight += wx * wy;
            }
        }

        share = weight > 0 ? shareSum / weight : 0;
        return weight > 0 ? logSum / weight : 0;
    }

    /// <summary>The ground's slope (rise over run) at each sample of a tile, from its heights.</summary>
    private float[] Slopes(TileId id)
    {
        float[] heights = new float[Count];
        Array.Fill(heights, float.NaN);
        _elevation.Fill(id, heights);
        double step = id.SizeDeg / HeightTile.Intervals;
        double stepM = step * 111_195.0;
        float H(int rr, int cc) => float.IsNaN(heights[rr * N + cc]) ? 0f : Math.Max(heights[rr * N + cc], 0f);
        var slope = new float[Count];
        for (int row = 0; row < N; row++)
        {
            double eastM = stepM * Math.Max(Math.Cos((id.South + row * step) * Math.PI / 180.0), 0.05);
            for (int column = 0; column < N; column++)
            {
                int c0 = Math.Max(column - 1, 0), c1 = Math.Min(column + 1, N - 1), r0 = Math.Max(row - 1, 0), r1 = Math.Min(row + 1, N - 1);
                double sx = (H(row, c1) - H(row, c0)) / ((c1 - c0) * eastM), sy = (H(r1, column) - H(r0, column)) / ((r1 - r0) * stepM);
                slope[row * N + column] = (float)Math.Sqrt(sx * sx + sy * sy);
            }
        }

        return slope;
    }

    private static float Steepest(float[] slope, int row, int column, int reach)
    {
        float steepest = 0;
        for (int rr = Math.Max(row - reach, 0); rr <= Math.Min(row + reach, N - 1); rr++)
            for (int cc = Math.Max(column - reach, 0); cc <= Math.Min(column + reach, N - 1); cc++)
                steepest = Math.Max(steepest, slope[rr * N + cc]);
        return steepest;
    }

    // The DetailMaxLevel tiles' detail, made once for the finer tiles below each.
    private readonly ConcurrentDictionary<TileId, Lazy<float[][]>> _coarseLeaves = new();

    /// <summary>Leaf for a DetailMaxLevel tile, made once and shared: do not change it.</summary>
    private float[][] CoarseLeaf(TileId top) =>
        _coarseLeaves.GetOrAdd(top, t => new Lazy<float[][]>(() => TopLeaf(t))).Value;

    /// <summary>
    /// CoarseLeaf as the game shows it, rounded and through the JPEG: the finer tiles start from this,
    /// so where they add nothing they match the tile above exactly (the JPEG had softened a halo round
    /// the kinds of ground that the unrounded numbers still hold, and it came back).
    /// </summary>
    private float[][] CoarseShown(TileId top) =>
        _coarseShown.GetOrAdd(top, t => new Lazy<float[][]>(() => CoarseLeaf(t) is { } leaf ? AsStored(leaf) : null)).Value;

    private readonly ConcurrentDictionary<TileId, Lazy<float[][]>> _coarseShown = new();

    /// <summary>
    /// The detail of the DetailMaxLevel tile above <paramref name="id"/>, read bilinearly at this
    /// tile's samples: what the game shows here with no finer tile (the same as Upsample, level by
    /// level). A copy, so the caller can change it.
    /// </summary>
    private float[][] AncestorDetail(TileId id)
    {
        TileId top = id;
        while (top.Level > _recipe.DetailMaxLevel) top = top.Parent;
        float[][] coarse = CoarseShown(top);
        if (coarse == null) return null;
        int intervals = HeightTile.Intervals;
        double step = id.SizeDeg / intervals, topStep = top.SizeDeg / intervals;
        var planes = new float[3][];
        for (int p = 0; p < 3; p++) planes[p] = new float[Count];
        for (int row = 0; row < N; row++)
        {
            double fy = (id.South + row * step - top.South) / topStep;
            int y0 = Math.Clamp((int)Math.Floor(fy), 0, intervals - 1);
            float ty = (float)(fy - y0);
            for (int column = 0; column < N; column++)
            {
                double fx = (id.West + column * step - top.West) / topStep;
                int x0 = Math.Clamp((int)Math.Floor(fx), 0, intervals - 1);
                float tx = (float)(fx - x0);
                int a = y0 * N + x0;
                for (int p = 0; p < 3; p++)
                {
                    float[] c = coarse[p];
                    float south = c[a] + (c[a + 1] - c[a]) * tx, north = c[a + N] + (c[a + N + 1] - c[a + N]) * tx;
                    planes[p][row * N + column] = south + (north - south) * ty;
                }
            }
        }

        return planes;
    }

    private static float Ratio(float picture, float predicted) =>
        Math.Clamp(picture / Math.Max(predicted, 0.004f), 0.4f, 1.95f);

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Gives each edited pixel a soft average of the detail of the unedited land round it, out to
    /// about BlendKm (a box blur of the known pixels, three times over, divided by a
    /// blur of where they are). A drained valley then has the brightness and tint of the slopes
    /// round it without a seam, where spreading the nearest values inwards smears into streaks
    /// and no detail at all leaves a flat scar. With no land in reach, the detail is 1.
    /// </summary>
    /// <summary>Pixels to a side of the chunks CopyChunks copies, and how many places it tries for each.</summary>
    private const int ChunkSize = 4, ChunkTries = 80;

    /// <summary>
    /// Gives changed pixels with no copied pattern (most of them at the coarse levels, where the 2 km
    /// picture is too coarse to copy a patch's pattern from) the detail of real land of their own
    /// kind nearby, in chunks of ChunkSize pixels: each chunk takes the values of a chunk within
    /// radius whose pixels are unchanged, known and mostly the same kind. Without it, a big restored
    /// area had only the average of the land round it, and showed as a smooth, flat blob in the
    /// textured forest. The places tried come from a hash of the chunk's place in the world, so the
    /// tiles either side of a border pick the same. Chunks with no such land nearby are left for
    /// BlendFromAround.
    /// </summary>
    private static void CopyChunks(int w, int h, long px0, long py0, int radius, bool[] known, bool[] edited, bool[] patterned, byte[] kinds, float[] r, float[] g, float[] b)
    {
        long cx0 = FloorDiv(px0, ChunkSize), cy0 = FloorDiv(py0, ChunkSize);
        long cx1 = FloorDiv(px0 + w - 1, ChunkSize), cy1 = FloorDiv(py0 + h - 1, ChunkSize);
        var copied = new List<(int To, int From)>();
        // Only land that was unchanged to begin with is copied from, never a chunk copied just
        // before, so the result doesn't depend on the order the chunks are done in.
        var wasEdited = (bool[])edited.Clone();
        var wasKnown = (bool[])known.Clone();
        Span<int> kindCount = stackalloc int[Cover.Count];
        for (long cy = cy0; cy <= cy1; cy++)
        {
            for (long cx = cx0; cx <= cx1; cx++)
            {
                // The chunk's changed pixels that need detail, and their usual kind.
                int ox = (int)(cx * ChunkSize - px0), oy = (int)(cy * ChunkSize - py0);
                kindCount.Clear();
                int needing = 0;
                for (int y = Math.Max(oy, 0); y < Math.Min(oy + ChunkSize, h); y++)
                {
                    for (int x = Math.Max(ox, 0); x < Math.Min(ox + ChunkSize, w); x++)
                    {
                        int i = y * w + x;
                        if (!edited[i] || (patterned != null && patterned[i]) || kinds[i] >= Cover.Count) continue;
                        needing++;
                        kindCount[kinds[i]]++;
                    }
                }

                if (needing == 0) continue;
                int kind = 0;
                for (int k = 1; k < Cover.Count; k++)
                {
                    if (kindCount[k] > kindCount[kind]) kind = k;
                }

                ulong hash = (ulong)(cx * 73856093L ^ cy * 19349663L) * 0x9E3779B97F4A7C15UL;
                for (int t = 0; t < ChunkTries; t++)
                {
                    hash ^= hash >> 29;
                    hash *= 0xBF58476D1CE4E5B9UL;
                    hash ^= hash >> 32;
                    int dx = (int)(hash % (ulong)(2 * radius + 1)) - radius;
                    int dy = (int)((hash >> 20) % (ulong)(2 * radius + 1)) - radius;
                    int good = 0, total = 0;
                    for (int y = Math.Max(oy, 0); y < Math.Min(oy + ChunkSize, h); y++)
                    {
                        for (int x = Math.Max(ox, 0); x < Math.Min(ox + ChunkSize, w); x++)
                        {
                            total++;
                            int sx = x + dx, sy = y + dy;
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            int s = sy * w + sx;
                            if (wasKnown[s] && !wasEdited[s] && kinds[s] == kind) good++;
                        }
                    }

                    if (good * 10 < total * 9) continue;
                    copied.Clear();
                    for (int y = Math.Max(oy, 0); y < Math.Min(oy + ChunkSize, h); y++)
                    {
                        for (int x = Math.Max(ox, 0); x < Math.Min(ox + ChunkSize, w); x++)
                        {
                            int i = y * w + x, sx = x + dx, sy = y + dy;
                            if (!edited[i] || (patterned != null && patterned[i])) continue;
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            int s = sy * w + sx;
                            if (!wasKnown[s] || wasEdited[s]) continue;
                            copied.Add((i, s));
                        }
                    }

                    // Only the chunk's pattern, its light and dark against its own average, like a
                    // copied patch: BlendFromAround then lays it on the average of the land round.
                    // Copying the values outright gave each chunk the brightness of the place it
                    // came from, and a new desert showed a grid of soft squares 2 km across.
                    float mr = 0, mg = 0, mb = 0;
                    foreach (var (_, from) in copied)
                    {
                        mr += r[from];
                        mg += g[from];
                        mb += b[from];
                    }

                    if (copied.Count == 0 || mr <= 0 || mg <= 0 || mb <= 0) break;
                    mr /= copied.Count;
                    mg /= copied.Count;
                    mb /= copied.Count;
                    foreach (var (to, from) in copied)
                    {
                        r[to] = r[from] / mr;
                        g[to] = g[from] / mg;
                        b[to] = b[from] / mb;
                        patterned[to] = true;
                    }

                    break;
                }
            }
        }
    }

    private static void BlendFromAround(int w, int h, int radius, bool[] known, bool[] edited, bool[] patterned, byte[] kinds, params float[][] planes)
    {
        // The average over all the land round, and for each kind of ground among the changed
        // pixels, over the land of that kind round them. A changed pixel takes the average of its
        // own kind where there's enough of it: restored forest takes the light and dark of real
        // forest nearby, not of the pale pasture round it, which made big restored areas lighter
        // than the forest next to them.
        // The averages are about 60 km across and very smooth, so they're worked out on a grid of
        // Coarse x Coarse pixels and blended back between its points: 16 times fewer pixels to blur,
        // which at full resolution was most of the time of the detail bake. kind 255: all land.
        const int Coarse = 4;
        int lw = (w + Coarse - 1) / Coarse, lh = (h + Coarse - 1) / Coarse;
        int lowRadius = Math.Max(1, (int)Math.Round(radius / (double)Coarse));
        (float[] Weight, float[][] Sums) Average(byte kind)
        {
            var weight = new float[lw * lh];
            var sums = new float[planes.Length][];
            for (int p = 0; p < planes.Length; p++) sums[p] = new float[lw * lh];
            const float share = 1f / (Coarse * Coarse);
            for (int y = 0; y < h; y++)
            {
                int row = y / Coarse * lw;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (!known[i] || edited[i] || (kind != 255 && kinds[i] != kind)) continue;
                    int cell = row + x / Coarse;
                    weight[cell] += share;
                    for (int p = 0; p < planes.Length; p++) sums[p][cell] += planes[p][i] * share;
                }
            }

            for (int pass = 0; pass < 3; pass++)
            {
                BoxBlur(weight, lw, lh, lowRadius);
                foreach (float[] sum in sums) BoxBlur(sum, lw, lh, lowRadius);
            }

            return (weight, sums);
        }

        // A coarse grid's value at a pixel, blended between the four nearest grid points.
        float At(float[] grid, int i)
        {
            int x = i % w, y = i / w;
            float fx = Math.Clamp((x + 0.5f) / Coarse - 0.5f, 0f, lw - 1), fy = Math.Clamp((y + 0.5f) / Coarse - 0.5f, 0f, lh - 1);
            int ix = Math.Min((int)fx, lw - 2 < 0 ? 0 : lw - 2), iy = Math.Min((int)fy, lh - 2 < 0 ? 0 : lh - 2);
            float tx = Math.Clamp(fx - ix, 0f, 1f), ty = Math.Clamp(fy - iy, 0f, 1f);
            int ix1 = Math.Min(ix + 1, lw - 1), iy1 = Math.Min(iy + 1, lh - 1);
            return (grid[iy * lw + ix] * (1 - tx) + grid[iy * lw + ix1] * tx) * (1 - ty) + (grid[iy1 * lw + ix] * (1 - tx) + grid[iy1 * lw + ix1] * tx) * ty;
        }

        var all = Average(255);
        var byKind = new Dictionary<byte, (float[] Weight, float[][] Sums)>();
        for (int i = 0; i < w * h; i++)
        {
            if (edited[i] && kinds[i] < Cover.Count && !byKind.ContainsKey(kinds[i])) byKind[kinds[i]] = default;
        }

        foreach (byte kind in byKind.Keys.ToList()) byKind[kind] = Average(kind);

        // The typical detail over the whole window, of each kind and of all land.
        var windowMean = new Dictionary<byte, float[]>();
        float[] allMean = null;
        {
            var sumAll = new double[planes.Length];
            long countAll = 0;
            var perKind = new Dictionary<byte, (double[] Sum, long Count)>();
            for (int i = 0; i < w * h; i++)
            {
                if (!known[i] || edited[i]) continue;
                for (int p = 0; p < planes.Length; p++) sumAll[p] += planes[p][i];
                countAll++;
                byte k = kinds[i];
                if (k >= Cover.Count || !byKind.ContainsKey(k)) continue;
                if (!perKind.TryGetValue(k, out var acc)) acc = (new double[planes.Length], 0);
                for (int p = 0; p < planes.Length; p++) acc.Sum[p] += planes[p][i];
                perKind[k] = (acc.Sum, acc.Count + 1);
            }

            if (countAll > 100) allMean = sumAll.Select(s => (float)(s / countAll)).ToArray();
            foreach (var (k, acc) in perKind)
            {
                if (acc.Count > 100) windowMean[k] = acc.Sum.Select(s => (float)(s / acc.Count)).ToArray();
            }
        }

        Span<float> around = stackalloc float[3];
        for (int i = 0; i < w * h; i++)
        {
            if (!edited[i]) continue;
            var (weightGrid, sumGrids) = kinds[i] < Cover.Count && At(byKind[kinds[i]].Weight, i) >= SameKindShare ? byKind[kinds[i]] : all;
            float weightHere = At(weightGrid, i);
            byte kind = kinds[i] < Cover.Count ? kinds[i] : (byte)255;
            float[] typical = kind != 255 && windowMean.TryGetValue(kind, out float[] mean) ? mean : allMean;
            for (int p = 0; p < planes.Length; p++)
            {
                // Little or no land of its kind within reach (the middle of a big clearing turned back
                // to forest): lean on the typical detail of that kind over the whole window, a few
                // hundred km, rather than none at all, which painted it as a pale haze.
                float sumHere = At(sumGrids[p], i);
                around[p] = typical != null
                    ? (sumHere + FallbackWeight * typical[p]) / (weightHere + FallbackWeight)
                    : weightHere > 1e-4f ? sumHere / weightHere : 1f;
            }

            for (int p = 0; p < planes.Length; p++)
            {
                // A copied pattern (light and dark round 1) rides on the average of the land round it.
                planes[p][i] = patterned != null && patterned[i] ? around[p] * planes[p][i] : around[p];
            }

            known[i] = true;
        }
    }

    /// <summary>
    /// How much lighter or darker than its patch's average a copied pattern may make a pixel. Where
    /// few places nearby could be copied from, the same few were copied over and over, and their
    /// brightest spots (salt and bare ground in the Hungry Steppe) repeated as blotches every few
    /// km; from 0.25 to 4 times, the range is now three quarters to a third more.
    /// </summary>
    private const float PatternLow = 0.75f, PatternHigh = 1.33f;

    /// <summary>The least share of the land averaged over that must be of a changed pixel's own kind for it to take that kind's average.</summary>
    private const float SameKindShare = 0.03f;

    /// <summary>How much the typical detail of the whole window counts against the land within reach (a share of it).</summary>
    private const float FallbackWeight = 0.05f;

    /// <summary>The average linear colour of the picture over the land a patch was copied from.</summary>
    private static (float R, float G, float B) PatchMean(IWorldPicture picture, long blockX, long blockY, int dx, int dy, double ratio)
    {
        long x0 = (long)Math.Floor((blockX * PatchMap.Block + dx) / ratio), x1 = (long)Math.Ceiling(((blockX + 1) * PatchMap.Block + dx) / ratio);
        long y0 = (long)Math.Floor((blockY * PatchMap.Block + dy) / ratio), y1 = (long)Math.Ceiling(((blockY + 1) * PatchMap.Block + dy) / ratio);
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (long y = y0; y < y1; y++)
        {
            for (long x = x0; x < x1; x++)
            {
                if (!picture.TryGet(x, y, out byte sr, out byte sg, out byte sb)) continue;
                r += ColourTable.SrgbToLinear[sr];
                g += ColourTable.SrgbToLinear[sg];
                b += ColourTable.SrgbToLinear[sb];
                n++;
            }
        }

        return n == 0 ? (0f, 0f, 0f) : ((float)(r / n), (float)(g / n), (float)(b / n));
    }

    /// <summary>How far round a drained or refilled place the detail is averaged, in km, the same at every level so neighbouring tiles agree.</summary>
    private const double BlendKm = 20;

    /// <summary>Replaces each value with the mean of the (2r+1) square round it, clipped to the picture.</summary>
    private static void BoxBlur(float[] values, int w, int h, int r) => Filters.BoxBlur(values, w, h, r);

    /// <summary>Spreads known values into the gaps, ring by ring; anything left becomes 1.</summary>
    private static void FillUnknown(int w, int h, bool[] known, params float[][] planes)
    {
        var has = (bool[])known.Clone();
        var next = new List<int>();
        for (int ring = 0; ring < 24; ring++)
        {
            next.Clear();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (has[y * w + x]) continue;
                    bool touches = (x > 0 && has[y * w + x - 1]) || (x < w - 1 && has[y * w + x + 1])
                                   || (y > 0 && has[(y - 1) * w + x]) || (y < h - 1 && has[(y + 1) * w + x]);
                    if (touches) next.Add(y * w + x);
                }
            }

            if (next.Count == 0) break;
            foreach (int at in next)
            {
                int x = at % w, y = at / w, found = 0;
                foreach (float[] p in planes) p[at] = 0f;
                foreach (int n in new[] { at - 1, at + 1, at - w, at + w })
                {
                    if (n < 0 || n >= w * h || !has[n] || (n == at - 1 && x == 0) || (n == at + 1 && x == w - 1)) continue;
                    found++;
                    foreach (float[] p in planes) p[at] += p[n];
                }

                foreach (float[] p in planes) p[at] /= Math.Max(found, 1);
            }

            foreach (int at in next) has[at] = true;
        }

        for (int i = 0; i < has.Length; i++)
        {
            if (has[i]) continue;
            foreach (float[] p in planes) p[i] = 1f;
        }
    }

    /// <summary>The parent of four tiles: a small weighted average, edge samples from edge samples only.</summary>
    private static float[][] Shrink(Built[] children)
    {
        const int fine = HeightTile.Intervals * 2 + 1;
        var result = new float[3][];
        for (int p = 0; p < 3; p++)
        {
            var grid = new float[fine * fine];
            for (int i = 0; i < 4; i++)
            {
                int offsetX = (i & 1) * HeightTile.Intervals, offsetY = (i >> 1) * HeightTile.Intervals;
                float[] plane = children[i].Planes?[p];
                for (int row = 0; row < N; row++)
                {
                    for (int column = 0; column < N; column++)
                    {
                        grid[(row + offsetY) * fine + column + offsetX] = plane == null ? 1f : plane[row * N + column];
                    }
                }
            }

            var heights = new float[Count];
            for (int row = 0; row < N; row++)
            {
                for (int column = 0; column < N; column++)
                {
                    int at = row * 2 * fine + column * 2;
                    bool edgeRow = row == 0 || row == N - 1, edgeColumn = column == 0 || column == N - 1;
                    float value;
                    if (edgeRow && edgeColumn) value = grid[at];
                    else if (edgeRow) value = (grid[at - 1] + 2f * grid[at] + grid[at + 1]) * 0.25f;
                    else if (edgeColumn) value = (grid[at - fine] + 2f * grid[at] + grid[at + fine]) * 0.25f;
                    else
                    {
                        value = (grid[at - fine - 1] + grid[at - fine + 1] + grid[at + fine - 1] + grid[at + fine + 1]
                                 + 2f * (grid[at - 1] + grid[at + 1] + grid[at - fine] + grid[at + fine]) + 4f * grid[at]) * 0.0625f;
                    }

                    heights[row * N + column] = value;
                }
            }

            result[p] = heights;
        }

        return result;
    }

    /// <summary>Ground (sq km) where the tile's multipliers differ from the tile above by more than DetailTolerance.</summary>
    private double ChangedKm2(float[][] up, float[][] child, TileId id)
    {
        int offsetX = (id.X & 1) * HeightTile.Intervals, offsetY = (id.Y & 1) * HeightTile.Intervals;
        const int fine = HeightTile.Intervals * 2 + 1;
        double stepKm = id.SizeDeg / HeightTile.Intervals * 111.195, changed = 0;
        float limit = (float)_recipe.DetailTolerance;
        for (int row = 0; row < N; row++)
        {
            double latitude = id.South + id.SizeDeg * row / HeightTile.Intervals;
            double area = stepKm * stepKm * Math.Max(Math.Cos(latitude * Math.PI / 180.0), 0.01);
            for (int column = 0; column < N; column++)
            {
                int at = row * N + column, above = (row + offsetY) * fine + column + offsetX;
                for (int p = 0; p < 3; p++)
                {
                    float parent = up == null ? 1f : up[p][above];
                    if (Math.Abs(child[p][at] - parent) > limit)
                    {
                        changed += area;
                        break;
                    }
                }
            }
        }

        return changed;
    }

    private void WriteTile(TileId id, float[][] planes)
    {
        using var _p = Profile.Time("detail: encode and write");
        byte[] file = Encode(planes);
        string path = Path.Combine(_output, id.PathWith(SurfaceTile.DetailExtension));
        string folder = Path.GetDirectoryName(path)!;
        if (_folders.TryAdd(folder, true)) Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, file);
        Interlocked.Increment(ref _tiles[id.Level]);
        Interlocked.Add(ref _bytes[id.Level], file.Length);
    }

    private byte[] Encode(float[][] planes)
    {
        var data = new byte[3 * Count];
        for (int p = 0; p < 3; p++)
        {
            for (int i = 0; i < Count; i++)
            {
                float value = planes == null ? 1f : planes[p][i];
                data[p * Count + i] = (byte)Math.Clamp(MathF.Round(value * Scale), 0f, 255f);
            }
        }

        return new SurfaceTile(3, data).Encode(rgb => Jpeg.Encode(rgb, N, N, _recipe.ColourQuality), true, BakeSettings.Zlib);
    }

    /// <summary>The planes as the game will read them back from the pack: rounded and through the JPEG.</summary>
    private float[][] AsStored(float[][] planes)
    {
        SurfaceTile tile = SurfaceTile.Decode(Encode(planes), f => Jpeg.Decode(f, out _, out _));
        var stored = new float[3][];
        for (int p = 0; p < 3; p++)
        {
            stored[p] = new float[Count];
            for (int i = 0; i < Count; i++) stored[p][i] = tile.Data[p * Count + i] / Scale;
        }

        return stored;
    }
}
