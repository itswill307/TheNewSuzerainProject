using System;
using System.Collections.Generic;
using System.IO;

namespace Tns.Core.Terrain;

/// <summary>
/// The terrain the game is running with: an ordered list of packs. A pack is a folder of tile
/// files laid out as level/x/y.tnsh (or .tnsc, .tnsw for surface packs). Later packs win, so a
/// mod replaces a tile simply by containing a file with the same level/x/y.
/// </summary>
public sealed class TerrainPackSet
{
    /// <summary>The file extension of this kind of tile, such as ".tnsh".</summary>
    public string Extension { get; }

    /// <param name="extension">The tile files' extension.</param>
    /// <param name="indexName">The index listing this set's tiles (PackIndex), if not tiles.idx: the
    /// colour pack lists the tiles holding each half in colour.idx and pattern.idx.</param>
    /// <param name="colourPackHalf">For one half of a colour pack (ColourPackTile.HasColour or
    /// HasPattern): a pack without that index is listed folder by folder, keeping only the files
    /// that hold the half.</param>
    public TerrainPackSet(string extension = HeightTile.FileExtension, string indexName = null, byte colourPackHalf = 0)
    {
        Extension = extension;
        _indexName = indexName ?? PackIndex.FileName;
        _half = colourPackHalf;
    }

    private readonly string _indexName;
    private readonly byte _half;
    private readonly List<string> _roots = new();
    // Which pack supplies each tile. Later packs overwrite earlier entries.
    private readonly Dictionary<TileId, int> _owner = new();
    private readonly Dictionary<TileId, int> _branchLevels = new();

    public IReadOnlyList<string> Roots => _roots;
    public int TileCount => _owner.Count;
    public int MaxLevel { get; private set; } = -1;

    /// <summary>True if the last pack added was read from its index (tiles.idx) rather than its folders.</summary>
    public bool LastFromIndex { get; private set; }

    /// <summary>How many finer tiles of the packs beneath the last pack added were hidden by it.</summary>
    public int LastHidden { get; private set; }

    /// <summary>
    /// Adds a pack on top of the ones already added, from its index (PackIndex) if it has one,
    /// otherwise by scanning its folders for tiles. Returns how many tiles it holds.
    ///
    /// With hidesFinerBelow (mods): where the pack stops, the packs beneath stop too. Each of its
    /// tiles with none of its own finer tiles below hides every finer tile of the packs beneath,
    /// so zooming in never brings back the ground the mod replaced. A mod that changes a place
    /// replaces it at every level down to its own deepest there.
    /// </summary>
    public int AddPack(string root, bool hidesFinerBelow = false)
    {
        int packIndex = _roots.Count;
        _roots.Add(root);
        LastHidden = 0;
        if (!Directory.Exists(root)) return 0;

        List<TileId> tiles = ListTiles(root);
        if (hidesFinerBelow && _owner.Count > 0) HideBelow(tiles);
        int found = 0;
        foreach (TileId id in tiles)
        {
            _owner[id] = packIndex;
            AddBranch(id);
            found++;
        }

        return found;
    }

    private List<TileId> ListTiles(string root)
    {
        List<TileId> indexed = PackIndex.Read(root, Extension, _indexName);
        LastFromIndex = indexed != null;
        var tiles = new List<TileId>();
        foreach (TileId id in indexed ?? (IEnumerable<TileId>)PackIndex.Scan(root, Extension))
        {
            if (!id.IsValid) continue;
            if (indexed == null && _half != 0 && (ColourPackTile.FlagsOf(Path.Combine(root, id.PathWith(Extension))) & _half) == 0) continue;
            tiles.Add(id);
        }

        return tiles;
    }

    private void AddBranch(TileId id)
    {
        for (TileId ancestor = id; ancestor.Level >= 0; ancestor = ancestor.Parent)
        {
            if (_branchLevels.TryGetValue(ancestor, out int deepest) && deepest >= id.Level) break;
            _branchLevels[ancestor] = id.Level;
        }

        if (id.Level > MaxLevel) MaxLevel = id.Level;
    }

    /// <summary>Removes the tiles already added that lie below a tile of these with none of its own below it.</summary>
    private void HideBelow(List<TileId> tiles)
    {
        var parents = new HashSet<TileId>();
        foreach (TileId id in tiles)
        {
            if (id.Level > 0) parents.Add(id.Parent);
        }

        var ends = new HashSet<TileId>();
        foreach (TileId id in tiles)
        {
            if (!parents.Contains(id)) ends.Add(id);
        }

        var hidden = new List<TileId>();
        foreach (TileId id in _owner.Keys)
        {
            for (TileId ancestor = id.Parent; ancestor.Level >= 0; ancestor = ancestor.Parent)
            {
                if (ends.Contains(ancestor)) { hidden.Add(id); break; }
            }
        }

        if (hidden.Count == 0) return;
        foreach (TileId id in hidden) _owner.Remove(id);
        _branchLevels.Clear();
        MaxLevel = -1;
        foreach (TileId id in _owner.Keys) AddBranch(id);
        LastHidden = hidden.Count;
    }

    public bool Has(TileId id) => _owner.ContainsKey(id);

    /// <summary>Deepest stored detail on this branch, including a coarser tile used as fallback.</summary>
    public int MaxDetailLevelFor(TileId id)
    {
        if (_branchLevels.TryGetValue(id, out int level)) return level;
        while (id.Level > 0)
        {
            id = id.Parent;
            if (Has(id)) return id.Level;
        }

        return -1;
    }

    /// <summary>Full path of the file that supplies a tile, or null if no pack has it.</summary>
    public string PathOf(TileId id) =>
        _owner.TryGetValue(id, out int pack) ? Path.Combine(_roots[pack], id.PathWith(Extension)) : null;

    public SurfaceTile LoadSurface(TileId id, Func<byte[], byte[]> decodeColour = null)
    {
        string path = PathOf(id);
        return path == null ? null : SurfaceTile.Decode(File.ReadAllBytes(path), decodeColour);
    }

    public HeightTile Load(TileId id)
    {
        string path = PathOf(id);
        return path == null ? null : HeightTile.Decode(File.ReadAllBytes(path));
    }

    public IEnumerable<TileId> AllTiles => _owner.Keys;
}
