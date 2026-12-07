using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Tns.Core.Terrain;

namespace Tns.Map.Terrain;

/// <summary>
/// Draws the map as terrain tiles. Each frame it walks the tile tree from the two top tiles,
/// splitting any tile that looks too big on screen, and draws the tiles it ends up with.
///
/// Three kinds of tile describe the ground, each in its own packs and each only as detailed as
/// that place needs: heights, colour, and water (where the coast is). A drawn tile takes each
/// from its own tile if one exists and has loaded, else from the nearest loaded tile above it,
/// so there are never holes, and a place can have fine coastlines over coarse heights.
///
/// The same tiles serve the flat map and the globe: the shader folds them.
/// </summary>
public partial class TerrainRenderer : Node3D
{
    private const int GridQuads = 64;
    private const int DetailGridQuads = 128;
    private const int DetailGridStartLevel = 8;

    [Export] public ShaderMaterial Material;
    /// <summary>A tile is split into four when it would appear larger than this on screen.</summary>
    [Export] public double TilePixels = 256.0;

    /// <summary>
    /// Judge tile sizes in the screen's real pixels. The game lays its window out in a fixed
    /// 1600 x 900 frame, so on a 2560 x 1440 screen everything is drawn 1.6 times larger than that
    /// frame. Measured in the frame, a tile's 256 points could be stretched over up to 410 real
    /// pixels, which looks soft, most of all fully zoomed out. Measured in real pixels, a tile
    /// is split before any of its points covers more than one pixel: sharper on big screens, at
    /// the cost of more tiles. False measures in the 1600 x 900 frame, as before.
    /// </summary>
    [Export] public bool SharpOnBigScreens = true;

    /// <summary>
    /// SharpOnBigScreens only applies to tiles coarser than this level: the distant views, drawn from
    /// the colour, detail and coarse heights, which is where the softness showed. Close-up tiles
    /// (from the switch to level 7 on) are chosen as before, which keeps the land cover within the 2,048 layers a
    /// graphics card allows in one texture and the close-up views as fast as they were.
    /// </summary>
    [Export] public int SharpScreenMaxLevel = 6;
    /// <summary>How many tiles of each kind can be held on the graphics card at once.</summary>
    [Export] public int HeightLayers = 832;
    [Export] public int CoverLayers = 960;
    [Export] public int ColourLayers = 1056;
    [Export] public int WaterLayers = 1024;
    [Export] public int DetailLayers = 928;
    /// <summary>Use the artist-coloured 1946 pack. Also selectable with -- --authored-surface.</summary>
    [Export] public bool AuthoredSurface;
    private string _authoredFolder;

    /// <summary>The four-pack map's colour pack folder (ColourPackTile): distant colour and pattern in one pack.</summary>
    private const string ColourPackFolder = "colour";
    private string _surfaceFolder;
    /// <summary>
    /// Most tiles of each kind sent to the graphics card in one frame, and the time all kinds
    /// together may spend on it each frame (UploadBudgetMs). The time budget keeps a burst of
    /// arriving tiles from causing a stutter; the count only caps the extreme.
    /// </summary>
    [Export] public int MaxUploadsPerFrame = 48;
    [Export] public double UploadBudgetMs = 4.0;
    [Export] public int MaxTilesDrawn = 1200;
    /// <summary>
    /// Tiles deeper than this level are not used even where they exist. Lower it to see what
    /// each level adds, or as a low-detail setting for weak machines.
    /// </summary>
    [Export] public int MaxLevel = TileId.MaxSupportedLevel;
    /// <summary>
    /// Tiles down to this level are loaded at the start and kept for good (42 of each kind at
    /// level 2), so a place whose own tile is still loading shows a coarse picture, never a blank
    /// one: zooming out fast otherwise flashes grey rectangles.
    /// </summary>
    [Export] public int PinnedLevel = 2;

    /// <summary>
    /// Fast loading: fewer tiles to load, for slower machines or disks, keeping full detail where
    /// it matters most. Two things change:
    /// - Towards the edges of the screen, a tile may look up to <see cref="FastEdgeFactor"/> times
    ///   larger before it is split, so the middle of the screen, where you are looking, stays as
    ///   sharp as ever and the edges and the horizon use coarser tiles.
    /// - The extra-sharp distant colour and colour detail (levels 7 and 8, in the squares listed
    ///   for flat open ground and rainforests) are not used; they stop at
    ///   <see cref="FastColourMaxLevel"/>. Heights, land cover, coasts and the ground textures keep
    ///   their full detail everywhere.
    /// O toggles it in game (MapInput); -- --fast-loading starts with it on.
    /// </summary>
    [Export] public bool FastLoading;

    /// <summary>In fast loading, how many times larger a tile may look at the screen's edge before it is split.</summary>
    [Export] public double FastEdgeFactor = 2.0;

    /// <summary>In fast loading, the deepest distant colour and colour detail tiles used.</summary>
    [Export] public int FastColourMaxLevel = 6;

    /// <summary>The deepest level of a kind of tile used, given the quality setting.</summary>
    private int LevelCap(Layer layer) =>
        FastLoading && (layer == Colour || layer == Detail) ? Math.Min(MaxLevel, FastColourMaxLevel) : MaxLevel;

    private static double SmoothStep(double from, double to, double x)
    {
        double t = Math.Clamp((x - from) / (to - from), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// Use the regional versions of the close-up ground textures (ground/regional, chosen by
    /// ground/regions.png); false, or -- --ground-standard, uses the standard one everywhere.
    /// Kept to compare the two; remove once one is chosen.
    /// </summary>
    [Export] public bool RegionalGroundTextures = true;

    /// <summary>Compress the ground textures on the graphics card (BC7): about a quarter of the memory.</summary>
    [Export] public bool CompressGroundTextures = true;

    /// <summary>One kind of tile: its packs, its texture on the graphics card, and how much of it a picture needs.</summary>
    public sealed class Layer
    {
        public string Name;
        public TerrainTileCache Cache;
        public StringName Uniform;
        /// <summary>True if places may have none of this kind (land cover over open sea); the shader is told with layer -1.</summary>
        public bool Optional;
        /// <summary>Set when the layer cannot be drawn (land cover without its colour map).</summary>
        public bool Disabled;
        public readonly HashSet<int> InUse = new();
        /// <summary>The most different tiles of this kind one picture has needed.</summary>
        public int PeakInUse;
        public TerrainPackSet Packs => Cache.Packs;
        public double MemoryMb => Cache.Layers * (double)Cache.BytesPerLayer / (1 << 20);
    }

    public Layer Heights { get; private set; }
    public Layer Cover { get; private set; }
    public Layer Colour { get; private set; }
    public Layer Water { get; private set; }
    public Layer Detail { get; private set; }
    public IReadOnlyList<Layer> Layers => _layers;

    /// <summary>True when colour and water packs were found; otherwise the map shows an error.</summary>
    public bool HasSurface { get; private set; }

    /// <summary>Base packs with no tiles at all (not installed or not baked); the map shows an error naming them.</summary>
    public IReadOnlyList<string> MissingPacks { get; private set; } = Array.Empty<string>();

    /// <summary>Graphics memory reserved for all kinds of tile.</summary>
    public double MemoryMb => _layers.Sum(l => l.MemoryMb);

    /// <summary>Tiles drawn this frame.</summary>
    public int TilesDrawn { get; private set; }
    /// <summary>How many times this frame a tile had nothing of a kind to show, not even a coarse version (drawn blank grey).</summary>
    public int BlankTiles { get; private set; }
    private int _blankThisFrame;
    private int _fallbackThisFrame;

    /// <summary>How many times this frame a tile was drawn from a coarser stand-in because its own wasn't loaded yet, counting each kind of data separately.</summary>
    public int FallbackWindows { get; private set; }
    /// <summary>Deepest tile level drawn this frame.</summary>
    public int DeepestLevelDrawn { get; private set; }
    /// <summary>True once every tile on screen is showing its own, final heights, colour and water.</summary>
    public bool Settled { get; private set; }
    public TerrainPackSet Packs => Heights.Packs;
    public int LoadedTiles => _layers.Sum(l => l.Cache.LoadedTiles);

    private MapView _view;
    private readonly List<Layer> _layers = new();
    private ArrayMesh _grid;
    private ArrayMesh _detailGrid;
    private readonly List<MeshInstance3D> _pool = new();
    private readonly List<TileId> _selected = new();

    /// <summary>The tiles chosen for this frame (for tests).</summary>
    public IReadOnlyList<TileId> SelectedTiles => _selected;
    private readonly Stack<TileId> _stack = new();
    private readonly Vector4[] _windows = new Vector4[5];
    private Texture2DArray _coverColours;
    private ImageTexture _authoredMaterials;
    private CanvasLayer _missingPacksLayer;
    private long _frame;
    private int _deepestAvailable;

    private static readonly StringName TileRectName = "tile_rect";
    private static readonly StringName TileLevelName = "tile_level";

    public void Setup(MapView view)
    {
        _view = view;
        string[] args = OS.GetCmdlineUserArgs();
        _authoredFolder = args.Contains("--authored-surface-first-pass") ? "surface-authored-first-pass"
            : args.Contains("--authored-surface-materials") ? "surface-authored-materials" : "surface-authored";
        bool satelliteSurface = args.Contains("--satellite-surface");
        _baseAuthoredSurface = !satelliteSurface &&
            (AuthoredSurface || _authoredFolder != "surface-authored" || args.Contains("--authored-surface"));
        _mapCycle = ComparisonMaps(args, satelliteSurface || _baseAuthoredSurface);
        string surfaceFolder = _baseAuthoredSurface ? _authoredFolder : "surface";
        Heights = AddLayer("heights", "terrain", HeightTile.FileExtension, HeightLayers, Image.Format.R16,
            TerrainTileFormats.DecodeHeights, TerrainTileFormats.BlankHeights, "height_window", "height_tiles");
        Cover = AddLayer("cover", "cover", SurfaceTile.CoverExtension, CoverLayers, Image.Format.R8,
            TerrainTileFormats.DecodeCover, TerrainTileFormats.BlankWater, "cover_window", "cover_tiles");
        Cover.Optional = true;
        Water = AddLayer("water", "water", SurfaceTile.WaterExtension, WaterLayers, Image.Format.R8,
            TerrainTileFormats.DecodeWater, TerrainTileFormats.BlankWater, "water_window", "water_tiles");
        // The four-pack map: one colour pack (ColourPackTile) holding the distant colour and the
        // pattern, with the measured colour of each kind beside it. Used when the data has one.
        // The base map alone decides which kind it is: a mod's colour pack tiles never switch a
        // five-pack base over. Each half has its own tile tree (colour.idx, pattern.idx).
        Layer colour, detail;
        if (!_baseAuthoredSurface && BaseHasPack(ColourPackFolder, ColourPackTile.Extension))
        {
            surfaceFolder = ColourPackFolder;
            colour = CreateColourLayer(FindPacks(ColourPackFolder, ColourPackTile.Extension, "colour",
                ColourPackTile.ColourIndex, ColourPackTile.HasColour), decode: TerrainTileFormats.DecodePackColour);
            detail = CreateDetailLayer(FindPacks(ColourPackFolder, ColourPackTile.Extension, "pattern",
                ColourPackTile.PatternIndex, ColourPackTile.HasPattern), TerrainTileFormats.DecodePackPattern);
        }
        else
        {
            colour = CreateColourLayer(FindPacks(surfaceFolder, SurfaceTile.ColourExtension, "colour"));
            detail = _baseAuthoredSurface ? null : CreateDetailLayer(FindPacks("detail", SurfaceTile.DetailExtension, "detail"));
        }

        var (atlas, materials) = LoadCoverColours(_baseAuthoredSurface, surfaceFolder == ColourPackFolder ? colour.Packs : null, colour.Packs);
        SetSurface(surfaceFolder, colour, detail, atlas, materials);
        LoadGroundTextures();

        _grid = MapMeshBuilder.BuildTileGrid(GridQuads);
        _detailGrid = MapMeshBuilder.BuildTileGrid(DetailGridQuads);
        Material.SetShaderParameter("height_decode", TerrainTileFormats.HeightShaderDecode);
        // -- --pinned-level=N overrides the setting, to compare (-1 keeps nothing loaded for good).
        foreach (string arg in args)
        {
            if (arg.StartsWith("--pinned-level=") && int.TryParse(arg["--pinned-level=".Length..], out int level)) PinnedLevel = level;
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        int pinned = _layers.Where(l => !l.Disabled).Sum(l => l.Cache.LoadPinned(PinnedLevel));
        GD.Print($"Terrain: {pinned} coarse tiles (levels 0-{PinnedLevel}) loaded for good in {timer.ElapsedMilliseconds} ms.");
    }

    /// <summary>The folder name of the map on screen (base, other or its earlier copy).</summary>
    public string MapName => Path.GetFileName((_groundFolder ?? BaseFolder).TrimEnd('/', '\\'));

    public string SurfaceName => _surfaceFolder switch
    {
        "surface-authored-first-pass" => "Authored terrain (first pass)",
        "surface-authored-materials" => "Authored terrain (materials pass)",
        "surface-authored" => "Authored terrain (four packs)",
        ColourPackFolder => "Measured colour (four packs)",
        _ => "Satellite terrain (five packs)",
    };

    private static (string Folder, string Name)[] ComparisonMaps(string[] args, bool preferSatellite)
    {
        string data = Path.Combine(GameRoot, "data");
        string baseOverride = args.LastOrDefault(arg => arg.StartsWith("--data-base="))?["--data-base=".Length..];
        var baseMap = (baseOverride ?? Path.Combine(data, "base"), "The base map");
        string other = args.LastOrDefault(arg => arg.StartsWith("--other-map="))?["--other-map=".Length..];
        string global = Path.Combine(data, "sentinel2_global_level8");
        string selective = Path.Combine(data, "sentinel2_selective_level8");
        if (other == null && baseOverride == null && File.Exists(Path.Combine(selective, ColourPackFolder, ColourPackTile.PatternIndex)))
        {
            var selected = (selective, "Sentinel-2, selective level 8");
            if (Directory.Exists(global))
            {
                var full = (global, "Sentinel-2, global level 8");
                return preferSatellite ? [baseMap, full, selected] : [selected, baseMap, full];
            }
            return preferSatellite ? [baseMap, selected] : [selected, baseMap];
        }

        if (other == null)
        {
            string installed = Path.Combine(data, "modern_timeless");
            string archived = Path.GetFullPath(Path.Combine(GameRoot, "..", "terrain-bakes", "modern_timeless"));
            other = Directory.Exists(installed) ? installed : archived;
        }
        return [baseMap, (other, $"The other map ({Path.GetFileName(other.TrimEnd('/', '\\'))})")];
    }

    private (string Folder, string Name)[] _mapCycle;
    private bool _baseAuthoredSurface;
    internal int MapCycleLength => _mapCycle.Length;
    internal int MapCycleIndex { get; private set; }

    /// <summary>True while an M-key comparison map is shown.</summary>
    public bool OnOtherMap => MapCycleIndex != 0;

    /// <summary>True while the B key's earlier copy of the shown map is shown.</summary>
    public bool OnBefore { get; private set; }

    /// <summary>The folder the shown ground (colour, land cover, water) comes from.</summary>
    private string _groundFolder;

    /// <summary>The name of the folder beside a map that holds its earlier copy (B key).</summary>
    private const string BeforeSuffix = "_before";

    /// <summary>
    /// Cycle the comparison maps, keeping the camera and the
    /// heights: colour, pattern or detail, land cover and water all come from the map switched to.
    /// </summary>
    public string ToggleSurface(bool backward = false)
    {
        int step = backward ? MapCycleLength - 1 : 1;
        int next = (MapCycleIndex + step) % MapCycleLength;
        var (folder, name) = _mapCycle[next];
        return ShowMap(folder, name, next, before: false);
    }

    /// <summary>
    /// Switch between the map on screen (base or other) and its earlier copy in the folder beside
    /// it with "_before" added to its name, such as modern_timeless_before: the map as it was
    /// before a change to its bake, to see what the change did (test only).
    /// </summary>
    public string ToggleBefore()
    {
        var (current, mapName) = _mapCycle[MapCycleIndex];
        current = current.TrimEnd('/', '\\');
        if (OnBefore) return ShowMap(current, mapName, MapCycleIndex, before: false);
        string folder = current + BeforeSuffix;
        if (!Directory.Exists(folder)) return $"{mapName} has no earlier copy ({Path.GetFileName(folder)}).";
        return ShowMap(folder, $"{mapName}, before ({Path.GetFileName(folder)})", MapCycleIndex, before: true);
    }

    private string ShowMap(string folder, string name, int mapIndex, bool before)
    {
        bool authored = mapIndex == 0 && !before && _baseAuthoredSurface;
        bool four;
        string surfaceFolder;
        TerrainPackSet colourPacks, detailPacks, coverPacks, waterPacks;
        try
        {
            four = !authored && BaseHasPack(ColourPackFolder, ColourPackTile.Extension, folder);
            surfaceFolder = four ? ColourPackFolder : authored ? _authoredFolder : "surface";
            if (four)
            {
                colourPacks = FindPacks(ColourPackFolder, ColourPackTile.Extension, "colour", ColourPackTile.ColourIndex, ColourPackTile.HasColour, folder);
                detailPacks = FindPacks(ColourPackFolder, ColourPackTile.Extension, "pattern", ColourPackTile.PatternIndex, ColourPackTile.HasPattern, folder);
            }
            else
            {
                colourPacks = FindPacks(surfaceFolder, SurfaceTile.ColourExtension, "colour", baseFolder: folder);
                detailPacks = authored ? null : FindPacks("detail", SurfaceTile.DetailExtension, "detail", baseFolder: folder);
            }

            coverPacks = FindPacks("cover", SurfaceTile.CoverExtension, "cover", baseFolder: folder);
            waterPacks = FindPacks("water", SurfaceTile.WaterExtension, "water", baseFolder: folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(e.Message);
            return $"{name} unavailable. Its terrain packs could not be read.";
        }
        if (colourPacks.TileCount == 0 || detailPacks?.TileCount == 0 || waterPacks.TileCount == 0)
            return $"{name} unavailable. Install its terrain packs first.";

        // Prepare the coarse tiles before replacing any live samples. Old workers can finish
        // decoding into their retired caches, which are no longer uploaded by Refresh.
        var colour = CreateColourLayer(colourPacks, Colour.Cache.Texture, four ? TerrainTileFormats.DecodePackColour : null);
        var detail = detailPacks == null ? null : CreateDetailLayer(detailPacks, four ? TerrainTileFormats.DecodePackPattern : null);
        var cover = new Layer
        {
            Name = "cover", Uniform = "cover_window", Optional = true,
            Cache = new TerrainTileCache(coverPacks, CoverLayers, Image.Format.R8, TerrainTileFormats.DecodeCover,
                TerrainTileFormats.BlankWater, TerrainTileFormats.Texels, Cover.Cache.Texture),
        };
        var water = new Layer
        {
            Name = "water", Uniform = "water_window",
            Cache = new TerrainTileCache(waterPacks, WaterLayers, Image.Format.R8, TerrainTileFormats.DecodeWater,
                TerrainTileFormats.BlankWater, TerrainTileFormats.Texels, Water.Cache.Texture),
        };
        int warmLevel = Math.Max(0, PinnedLevel);
        var pinnedColour = colour.Cache.ReadPinned(warmLevel);
        var pinnedDetail = detail?.Cache.ReadPinned(warmLevel);
        var pinnedCover = cover.Cache.ReadPinned(warmLevel);
        var pinnedWater = water.Cache.ReadPinned(warmLevel);
        if (!HasRootTiles(pinnedColour) || (detail != null && !HasRootTiles(pinnedDetail)) || !HasRootTiles(pinnedWater))
        {
            detail?.Cache.Texture.Dispose();
            return $"{name} unavailable. Its coarse terrain tiles could not be loaded.";
        }

        var (atlas, materials) = LoadCoverColours(authored, four ? colourPacks : null, colourPacks, coverPacks);
        if (atlas == null)
        {
            detail?.Cache.Texture.Dispose();
            return $"{name} unavailable. Its land-cover palette could not be loaded.";
        }

        colour.Cache.UploadPinned(pinnedColour);
        detail?.Cache.UploadPinned(pinnedDetail);
        cover.Cache.UploadPinned(pinnedCover);
        water.Cache.UploadPinned(pinnedWater);
        _layers[_layers.IndexOf(Cover)] = cover;
        _layers[_layers.IndexOf(Water)] = water;
        Cover = cover;
        Water = water;
        MapCycleIndex = mapIndex;
        OnBefore = before;
        _groundFolder = folder;
        SetSurface(surfaceFolder, colour, detail, atlas, materials);
        Refresh();
        return $"{name}: {SurfaceName}";
    }

    private static bool HasRootTiles((TileId Id, byte[] Pixels)[] tiles) =>
        tiles.Any(tile => tile.Id == new TileId(0, 0, 0) && tile.Pixels != null) &&
        tiles.Any(tile => tile.Id == new TileId(0, 1, 0) && tile.Pixels != null);

    private Layer CreateColourLayer(TerrainPackSet packs, Texture2DArray texture = null, Func<byte[], byte[]> decode = null) => new()
    {
        Name = "colour", Uniform = "colour_window",
        Cache = new TerrainTileCache(packs, ColourLayers, Image.Format.Rgba8, decode ?? TerrainTileFormats.DecodeColour,
            TerrainTileFormats.BlankColour, TerrainTileFormats.Texels, texture),
    };

    private Layer CreateDetailLayer(TerrainPackSet packs, Func<byte[], byte[]> decode = null) => new()
    {
        Name = "detail", Uniform = "detail_window",
        Cache = new TerrainTileCache(packs, DetailLayers, Image.Format.Rgba8, decode ?? TerrainTileFormats.DecodeDetail,
            TerrainTileFormats.BlankDetail, TerrainTileFormats.Texels),
    };

    private void SetSurface(string folder, Layer colour, Layer detail, Texture2DArray atlas, ImageTexture materials)
    {
        Texture2DArray retiredDetail = Detail?.Cache.Texture;
        _layers.Remove(Colour);
        _layers.Remove(Detail);
        Colour = colour;
        Detail = detail;
        _layers.Insert(2, Colour);
        if (Detail != null) _layers.Add(Detail);
        _surfaceFolder = folder;
        AuthoredSurface = folder != "surface" && folder != ColourPackFolder;

        BindSurfaceTexture("colour_tiles", Colour.Cache.Texture);
        BindSurfaceTexture("detail_tiles", Detail?.Cache.Texture ?? Colour.Cache.Texture);
        Material.SetShaderParameter("use_satellite_detail", Detail != null);
        BindSurfaceTexture("cover_colours", atlas);
        BindSurfaceTexture("authored_materials", materials);
        Material.SetShaderParameter("use_authored_materials", materials != null);
        Material.SetShaderParameter("authored_has_confidence", materials != null && materials.HasMeta(ConfidenceMeta));
        Cover.Disabled = atlas == null;
        retiredDetail?.Dispose();
        _coverColours?.Dispose();
        _authoredMaterials?.Dispose();
        _coverColours = atlas;
        _authoredMaterials = materials;

        HasSurface = Colour.Packs.TileCount > 0 && Water.Packs.TileCount > 0;
        Material.SetShaderParameter("use_surface", HasSurface);
        _deepestAvailable = _layers.Max(l => l.Packs.MaxLevel);
        MissingPacks = _layers.Where(l => l.Packs.TileCount == 0).Select(l => l.Name).ToArray();
        _missingPacksLayer?.QueueFree();
        _missingPacksLayer = null;
        if (MissingPacks.Count > 0) ShowMissingPacks();
        LoadSeasons();
    }

    /// <summary>
    /// A test of seasonal colour and snow, from terrain seasons' and terrain snow's maps in the colour
    /// pack's seasons and snow folders. [ and ] step through the months (MapInput);
    /// -- --season=7 starts in July, --season=1,4,0.5 halfway from January to April;
    /// --seasons=&lt;folder&gt; reads another folder beside seasons, --season-place uses the
    /// place-by-place change (place_MM.png) at every zoom instead of each kind's, --no-snow leaves
    /// the snow out. Month 0 is the timeless map.
    /// </summary>
    public int SeasonMonth => _seasonA;

    public string SeasonName => _seasonA == 0 ? "Timeless (no season)"
        : !_seasonShown ? System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(_seasonA) + " (not on this map)"
        : System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(_seasonA)
          + (_seasonB != _seasonA ? $" to {System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(_seasonB)} at {_seasonBlend:0.00}" : "")
          + (_seasonSnow ? "" : ", no snow");

    private bool _seasonArgsRead;
    private int _seasonA, _seasonB;
    private float _seasonBlend;
    private bool _seasonSnow, _seasonShown;
    private string _snowVisibilityPath;

    /// <summary>Steps to the next or previous month (0, the timeless map, sits between December and January).</summary>
    public string StepSeason(int step)
    {
        int month = ((_seasonA + step) % 13 + 13) % 13;
        string problem = ApplySeason(month, month, 0f);
        return problem ?? $"Month: {SeasonName}";
    }

    /// <summary>Shows a month (0: none) at once, for the capture tests. Returns why it could not, or null.</summary>
    public string SeasonForTest(int month) => ApplySeason(month, month, 0f);

    private void LoadSeasons()
    {
        if (!_seasonArgsRead)
        {
            _seasonArgsRead = true;
            string spec = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--season="))?["--season=".Length..];
            if (spec != null)
            {
                string[] parts = spec.Split(',');
                _seasonA = int.Parse(parts[0]);
                _seasonB = parts.Length > 1 ? int.Parse(parts[1]) : _seasonA;
                _seasonBlend = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f;
            }
        }

        string problem = ApplySeason(_seasonA, _seasonB, _seasonBlend);
        if (problem != null) GD.Print($"Terrain: {problem}");
    }

    /// <summary>Shows a month (0: none). Returns why it could not, or null.</summary>
    private string ApplySeason(int first, int second, float blend)
    {
        Material.SetShaderParameter("use_seasons", false);
        Material.SetShaderParameter("use_snow", false);
        _seasonA = first;
        _seasonB = second;
        _seasonBlend = blend;
        _seasonSnow = false;
        _seasonShown = false;
        if (first == 0) return null;
        if (_surfaceFolder != ColourPackFolder) return "Months need a colour-pack map (the timeless map)";
        string[] args = OS.GetCmdlineUserArgs();
        string name = args.FirstOrDefault(a => a.StartsWith("--seasons="))?["--seasons=".Length..] ?? "seasons";
        string folder = Path.Combine(_groundFolder ?? BaseFolder, ColourPackFolder, name);
        bool place = args.Contains("--season-place");
        string KindPath(int month) => Path.Combine(folder, place ? "kind_neutral.png" : $"kind_{month:00}.png");
        string FarPath(int month) => Path.Combine(folder, $"{(place ? "place" : "far")}_{month:00}.png");
        if (!File.Exists(KindPath(first)) || !File.Exists(KindPath(second)) || !File.Exists(FarPath(first)) || !File.Exists(FarPath(second)))
            return $"No maps for that month in {folder}";

        Texture2DArray Kinds(string path)
        {
            using Image image = Image.LoadFromFile(path);
            image.Convert(Image.Format.Rgba8);
            int height = image.GetHeight() / 11;
            var layers = new Godot.Collections.Array<Image>();
            for (int k = 0; k < 11; k++) layers.Add(image.GetRegion(new Rect2I(0, k * height, image.GetWidth(), height)));
            var texture = new Texture2DArray();
            texture.CreateFromImages(layers);
            return texture;
        }

        ImageTexture Picture(string path) => ImageTexture.CreateFromImage(Image.LoadFromFile(path));

        var timer = System.Diagnostics.Stopwatch.StartNew();
        Texture2DArray kindsA = Kinds(KindPath(first));
        BindSurfaceTexture("season_kind_a", kindsA);
        BindSurfaceTexture("season_kind_b", second == first ? kindsA : Kinds(KindPath(second)));
        ImageTexture farA = Picture(FarPath(first));
        BindSurfaceTexture("season_far_a", farA);
        BindSurfaceTexture("season_far_b", second == first ? farA : Picture(FarPath(second)));
        // The cell's own change over its kinds' (adjust_MM), for the kinds up close. Older bakes have none.
        string AdjustPath(int month) => Path.Combine(folder, $"adjust_{month:00}.png");
        bool adjust = !place && File.Exists(AdjustPath(first)) && File.Exists(AdjustPath(second));
        if (adjust)
        {
            ImageTexture adjustA = Picture(AdjustPath(first));
            BindSurfaceTexture("season_adjust_a", adjustA);
            BindSurfaceTexture("season_adjust_b", second == first ? adjustA : Picture(AdjustPath(second)));
        }

        Material.SetShaderParameter("use_season_adjust", adjust);
        Material.SetShaderParameter("season_blend", blend);
        Material.SetShaderParameter("season_far_everywhere", place);
        Material.SetShaderParameter("use_seasons", true);
        _seasonShown = true;

        // Snow (terrain snow), from colour/snow beside the seasons folder, unless --no-snow: the share of the
        // ground under snow each month, and once for all months how much of it shows from above.
        string snowFolder = Path.Combine(_groundFolder ?? BaseFolder, ColourPackFolder, "snow");
        string SnowPath(int month) => Path.Combine(snowFolder, $"snow_{month:00}.png");
        string visibilityPath = Path.Combine(snowFolder, "snow_visibility.png");
        string kindsPath = Path.Combine(snowFolder, "visibility.txt");
        string treesPath = Path.Combine(snowFolder, "tree_visibility.png");
        _seasonSnow = !args.Contains("--no-snow") && File.Exists(SnowPath(first)) && File.Exists(SnowPath(second))
            && File.Exists(visibilityPath) && File.Exists(kindsPath) && File.Exists(treesPath);
        Material.SetShaderParameter("use_snow", _seasonSnow);
        if (_seasonSnow)
        {
            ImageTexture snowA = Picture(SnowPath(first));
            BindSurfaceTexture("snow_a", snowA);
            BindSurfaceTexture("snow_b", second == first ? snowA : Picture(SnowPath(second)));
            if (_snowVisibilityPath != visibilityPath)
            {
                BindSurfaceTexture("snow_cover_visibility", Picture(visibilityPath));
                BindSurfaceTexture("snow_tree_visibility", Picture(treesPath));
                Material.SetShaderParameter("snow_visibility", ReadSnowVisibility(kindsPath));
                _snowVisibilityPath = visibilityPath;
            }

            // Snow on little of the ground fades out: none shows below 10% of the ground, all of it from 60%,
            // so a place snowy only now and then (the monthly share is a five-year average) does not get a
            // thin white wash. Tests: -- --snow-curve=a,b tries other limits, --snow-curve=off turns it
            // off; --snow-white=r,g,b sets the snow's colour (sRGB, 0-1); --snow-forest-texture=x how much
            // of the canopy's pattern shows on snow among trees.
            float[] Numbers(string name) => args.FirstOrDefault(a => a.StartsWith(name))?[name.Length..].Split(',')
                .Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            float[] curve = args.Contains("--snow-curve=off") ? new[] { 0f, 0f } : Numbers("--snow-curve=") ?? new[] { 0.1f, 0.6f };
            Material.SetShaderParameter("snow_curve", curve is { Length: 2 } ? new Vector2(curve[0], curve[1]) : Vector2.Zero);
            float[] white = Numbers("--snow-white=");
            Material.SetShaderParameter("snow_colour", white is { Length: 3 } ? new Color(white[0], white[1], white[2]) : new Color(0.90f, 0.92f, 0.95f));
            float[] texture = Numbers("--snow-forest-texture=");
            Material.SetShaderParameter("snow_forest_texture", texture is { Length: 1 } ? texture[0] : 1.5f);
        }
        else if (File.Exists(SnowPath(first)) && !File.Exists(treesPath))
        {
            GD.Print($"Terrain: the snow in {snowFolder} is from an older terrain snow; bake it again.");
        }

        GD.Print($"Terrain: {SeasonName}, {(place ? "place by place" : "kind by kind")}, from {folder} ({timer.ElapsedMilliseconds} ms)");
        return null;
    }

    /// <summary>
    /// Each kind's visibility of snow from above, from visibility.txt (terrain snow): lines of a kind's name and a
    /// number, in Cover's order; # starts a comment.
    /// </summary>
    private static float[] ReadSnowVisibility(string path)
    {
        var values = new List<float>();
        foreach (string line in File.ReadLines(path))
        {
            string text = line.Split('#')[0].Trim();
            if (text.Length == 0) continue;
            string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            values.Add(float.Parse(parts[^1], System.Globalization.CultureInfo.InvariantCulture));
        }

        if (values.Count != 11) throw new InvalidDataException($"{path} has {values.Count} kinds, not 11.");
        return values.ToArray();
    }

    private void BindSurfaceTexture(StringName uniform, Texture texture)
    {
        // The material keeps its own reference. Retire the temporary Variant's reference now,
        // so an old detail array or palette can be released during play.
        using Variant value = texture == null ? default : (Variant)texture;
        Material.SetShaderParameter(uniform, value);
    }

    /// <summary>An error on screen, and in the log, naming the packs that are not there.</summary>
    private void ShowMissingPacks()
    {
        string folders = string.Join(", ", MissingPacks.Select(n => n switch
        {
            "heights" => "terrain", "colour" => _surfaceFolder, _ => n,
        }));
        string message =
            $"Terrain data is missing: no {string.Join(", ", MissingPacks)} tiles were found.\n" +
            $"The game needs these folders in data/base: {folders}.\n" +
            "Bake them with tools/terrain (see docs/terrain.md), or copy them from a build of the game.";
        GD.PushError(message);
        var layer = new CanvasLayer { Layer = 100 };
        var label = new Label
        {
            Text = message,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        label.AddThemeFontSizeOverride("font_size", 24);
        label.AddThemeColorOverride("font_color", new Color(1f, 0.55f, 0.5f));
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 8);
        layer.AddChild(label);
        AddChild(layer);
        _missingPacksLayer = layer;
    }

    /// <summary>
    /// The colour of each kind of ground (cover_colours.png, beside the land cover tiles): one
    /// world map per kind stacked top to bottom. A mod's copy replaces the base one.
    /// </summary>
    private (Texture2DArray Atlas, ImageTexture Materials) LoadCoverColours(bool authored, TerrainPackSet colourPack, TerrainPackSet colours, TerrainPackSet coverPacks = null)
    {
        const int width = 720, height = 360, kinds = 11;
        // The four-pack map keeps the kinds' colours in its colour pack; the five-pack one, beside the land cover.
        var roots = authored ? colours.Roots : colourPack != null ? colourPack.Roots : (coverPacks ?? Cover.Packs).Roots;
        for (int i = roots.Count - 1; i >= 0; i--)
        {
            string path = Path.Combine(roots[i], "cover_colours.png");
            if (!File.Exists(path)) continue;
            using Image atlas = Image.LoadFromFile(path);
            if (atlas == null || atlas.GetWidth() != width || atlas.GetHeight() != height * kinds)
            {
                GD.PushWarning($"Terrain: {path} should be {width} x {height * kinds} pixels; land cover is not drawn.");
                return (null, null);
            }

            atlas.Convert(Image.Format.Rgba8);
            var layers = new Godot.Collections.Array<Image>();
            for (int k = 0; k < kinds; k++) layers.Add(atlas.GetRegion(new Rect2I(0, k * height, width, height)));
            var texture = new Texture2DArray();
            Error result = texture.CreateFromImages(layers);
            foreach (Image layer in layers) layer.Dispose();
            if (result != Error.Ok)
            {
                GD.PushWarning($"Terrain: could not create the land-cover palette from {path} ({result}).");
                texture.Dispose();
                return (null, null);
            }
            // Keep material weights paired with the palette that supplied the atlas.
            return (texture, authored ? LoadAuthoredMaterials(roots[i]) : null);
        }

        if (Cover.Packs.TileCount > 0) GD.PushWarning("Terrain: land cover tiles found without cover_colours.png; they are not drawn.");
        return (null, null);
    }

    private static ImageTexture LoadAuthoredMaterials(string folder)
    {
        string path = Path.Combine(folder, "ground_materials.png");
        if (!File.Exists(path)) return null;
        using Image mask = Image.LoadFromFile(path);
        if (mask == null || mask.GetWidth() != 1440 || mask.GetHeight() != 720)
        {
            GD.PushWarning($"Terrain: {path} should be a 1440 x 720 ground material map.");
            return null;
        }
        // RGB holds sand, rock and the area where surface tiles retain geographic detail on zoom.
        // Alpha, when present, holds how sure the measured colour is (automatic areas).
        bool confidence = mask.DetectAlpha() != Image.AlphaMode.None;
        mask.Convert(Image.Format.Rgba8);
        var texture = ImageTexture.CreateFromImage(mask);
        if (confidence) texture.SetMeta(ConfidenceMeta, true);
        return texture;
    }

    private static readonly StringName ConfidenceMeta = "colour_confidence";

    /// <summary>Kinds of ground in land cover order (Cover in the terrain tool).</summary>
    private static readonly string[] KindNames =
        { "tree", "shrub", "grass", "crop", "built", "bare", "snow", "water", "wetland", "mangrove", "moss" };

    private Texture2DArray _groundTextures;
    private bool _showGroundTextures = true;

    /// <summary>Whether ground textures were found and loaded.</summary>
    public bool HasGroundTextures => _groundTextures != null || _authoredMaterials != null;

    /// <summary>
    /// Whether the close-up ground textures are drawn (P in game, for comparing with and without).
    /// Has no effect when none were loaded.
    /// </summary>
    public bool ShowGroundTextures
    {
        get => _showGroundTextures && HasGroundTextures;
        set
        {
            _showGroundTextures = value;
            Material.SetShaderParameter("use_ground_textures", value && _groundTextures != null);
            Material.SetShaderParameter("show_authored_grain", value);
        }
    }

    /// <summary>
    /// The close-up ground textures: ground/&lt;kind&gt;.png beside the cover folder of the base
    /// data or of a mod (a mod's copy of a kind replaces the base one). Each is the fine light and
    /// dark of real ground of that kind, as a multiplier times 128 (make_ground_textures.ps1). Kinds
    /// without one get none. All must be the same size.
    /// </summary>
    private void LoadGroundTextures()
    {
        // -- --ground-standard: the standard textures only, to compare with the regional ones.
        bool regional = RegionalGroundTextures && !OS.GetCmdlineUserArgs().Contains("--ground-standard");
        // -- --ground-uncompressed: to compare compressed with uncompressed.
        bool compress = CompressGroundTextures && !OS.GetCmdlineUserArgs().Contains("--ground-uncompressed");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var images = new Godot.Collections.Array<Image>();
        Vector2I size = default;
        var folders = Cover.Packs.Roots
            .Select(root => Path.Combine(Path.GetDirectoryName(root.TrimEnd('/', '\\')) ?? "", "ground"))
            .Reverse().ToList(); // a mod's first, then the base

        // A texture's layer, loading it the first time; -1 if no folder has it.
        int Load(string relative)
        {
            foreach (string folder in folders)
            {
                string path = Path.Combine(folder, relative);
                if (!File.Exists(path)) continue;
                // Compressing takes about 0.4 s a texture, so the result is kept in the user folder,
                // named after the file's path, size and time, and made again when the file changes.
                var file = new FileInfo(path);
                string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
                    System.Text.Encoding.UTF8.GetBytes(file.FullName)))[..12];
                string cached = $"user://ground_cache/{key}_{file.Length}_{file.LastWriteTimeUtc.Ticks}.res";
                Image image = compress && File.Exists(ProjectSettings.GlobalizePath(cached)) ? ResourceLoader.Load<Image>(cached) : null;
                if (image == null)
                {
                    image = Image.LoadFromFile(path);
                    if (image == null) return -1;
                    image.Convert(Image.Format.Rgba8);
                    image.GenerateMipmaps();
                    if (compress)
                    {
                        image.Compress(Image.CompressMode.Bptc);
                        Directory.CreateDirectory(ProjectSettings.GlobalizePath("user://ground_cache"));
                        ResourceSaver.Save(image, cached);
                    }
                }

                if (images.Count > 0 && image.GetSize() != size)
                {
                    GD.PushWarning($"Terrain: {path} is {image.GetSize()}, not {size} like the other ground textures; left out.");
                    return -1;
                }

                size = image.GetSize();
                images.Add(image);
                return images.Count - 1;
            }

            return -1;
        }

        var layerOfKind = KindNames.Select(kind => Load(kind + ".png")).ToArray();
        if (images.Count == 0) return;
        int standard = images.Count;

        // How much ground each kind's texture covers: sizes.txt ("<kind> <km>" lines) in the folder
        // its texture came from; 44 km if not given. Its regional versions cover the same.
        var kindKm = KindNames.Select(kind =>
        {
            string folder = folders.FirstOrDefault(f => File.Exists(Path.Combine(f, kind + ".png")));
            string sizes = folder == null ? null : Path.Combine(folder, "sizes.txt");
            if (sizes == null || !File.Exists(sizes)) return 44f;
            foreach (string line in File.ReadLines(sizes))
            {
                string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 2 && p[0] == kind && float.TryParse(p[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float km)) return km;
            }

            return 44f;
        }).ToArray();
        Material.SetShaderParameter("ground_kind_km", kindKm);

        // Regional versions: regions.png says which region and zone each square is in, regions.txt
        // names them, and regional/<kind>_<name>.png is the version for that kind there.
        var regionLayer = Enumerable.Repeat(-1, KindNames.Length * 16).ToArray();
        var zoneLayer = Enumerable.Repeat(-1, KindNames.Length * 16).ToArray();
        string mapFolder = regional ? folders.FirstOrDefault(f => File.Exists(Path.Combine(f, "regions.png"))) : null;
        if (mapFolder != null && File.Exists(Path.Combine(mapFolder, "regions.txt")))
        {
            foreach (string line in File.ReadLines(Path.Combine(mapFolder, "regions.txt")))
            {
                string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length != 3 || p[0].StartsWith('#') || !int.TryParse(p[1], out int id)) continue;
                bool zone = p[0] == "zone";
                if (!zone && p[0] != "region") continue;
                if (id <= 0 || id >= 16) continue;
                for (int k = 0; k < KindNames.Length; k++)
                {
                    if (layerOfKind[k] < 0) continue; // regional versions only for kinds with a standard one
                    int layer = Load(Path.Combine("regional", $"{KindNames[k]}_{p[2]}.png"));
                    if (zone) zoneLayer[k * 16 + id] = layer;
                    else regionLayer[k * 16 + id] = layer;
                }
            }

            Image map = Image.LoadFromFile(Path.Combine(mapFolder, "regions.png"));
            map.Convert(Image.Format.Rgb8);
            Material.SetShaderParameter("ground_regions", ImageTexture.CreateFromImage(map));
            Material.SetShaderParameter("ground_region_layer", regionLayer);
            Material.SetShaderParameter("ground_zone_layer", zoneLayer);
            Material.SetShaderParameter("use_ground_regions", images.Count > standard);
        }

        _groundTextures = new Texture2DArray();
        _groundTextures.CreateFromImages(images);
        Material.SetShaderParameter("ground_textures", _groundTextures);
        Material.SetShaderParameter("ground_layer", layerOfKind);
        Material.SetShaderParameter("use_ground_textures", _showGroundTextures);
        GD.Print($"Terrain: {standard} standard ground textures ("
                 + string.Join(", ", KindNames.Where((_, k) => layerOfKind[k] >= 0)) + $") and {images.Count - standard} regional, "
                 + $"{size.X} x {size.Y}{(compress ? ", compressed" : "")}, in {timer.ElapsedMilliseconds} ms.");
    }

    private Layer AddLayer(string name, string folder, string extension, int layers, Image.Format format,
        Func<byte[], byte[]> decode, byte[] blank, string windowUniform, string textureUniform, int size = TerrainTileFormats.Texels)
    {
        var layer = new Layer
        {
            Name = name,
            Cache = new TerrainTileCache(FindPacks(folder, extension, name), layers, format, decode, blank, size),
            Uniform = windowUniform,
        };
        Material.SetShaderParameter(textureUniform, layer.Cache.Texture);
        _layers.Add(layer);
        return layer;
    }

    /// <summary>
    /// The base pack, then every mod's pack of the same kind in name order. Later packs replace
    /// tiles of earlier ones. In the editor these sit in the project folder; in an exported
    /// game, beside the executable.
    /// </summary>
    private static string GameRoot => OS.HasFeature("editor")
        ? ProjectSettings.GlobalizePath("res://")
        : OS.GetExecutablePath().GetBaseDir();

    /// <summary>The startup map supplies the heights and the initial set of ground textures.</summary>
    private string BaseFolder => _mapCycle[0].Folder;

    /// <summary>True if the base map has this pack, with an index or at least one tile.</summary>
    private bool BaseHasPack(string folder, string extension, string baseFolder = null)
    {
        string pack = Path.Combine(baseFolder ?? BaseFolder, folder);
        return PackIndex.Read(pack, extension)?.Count > 0 || PackIndex.Scan(pack, extension).Any();
    }

    private TerrainPackSet FindPacks(string folder, string extension, string kind, string indexName = null, byte colourPackHalf = 0, string baseFolder = null)
    {
        string root = GameRoot;
        var packs = new TerrainPackSet(extension, indexName, colourPackHalf);
        int baseTiles = packs.AddPack(Path.Combine(baseFolder ?? BaseFolder, folder));
        GD.Print($"Terrain: base {kind} pack has {baseTiles} tiles" + (packs.LastFromIndex ? ", from its index." : ", found by listing its folders (no index)."));

        string mods = Path.Combine(root, "mods");
        if (Directory.Exists(mods))
        {
            foreach (string mod in Directory.EnumerateDirectories(mods).OrderBy(m => m, StringComparer.OrdinalIgnoreCase))
            {
                string pack = Path.Combine(mod, folder);
                if (!Directory.Exists(pack)) continue;
                // A full authored bake chose its own sparse tile tree. Inheriting a finer tile
                // dropped by this palette would put the old colours back when zooming in.
                bool fullPalette = folder == "surface-authored" && File.Exists(Path.Combine(pack, "palette.json"));
                var target = fullPalette ? new TerrainPackSet(extension, indexName, colourPackHalf) : packs;
                int tiles = target.AddPack(pack, hidesFinerBelow: !fullPalette);
                if (fullPalette)
                {
                    if (!target.Has(new TileId(0, 0, 0)) || !target.Has(new TileId(0, 1, 0)) ||
                        !File.Exists(Path.Combine(pack, "cover_colours.png")))
                    {
                        GD.PushWarning($"Terrain: skipping incomplete authored palette in {pack}.");
                        continue;
                    }
                    packs = target;
                }
                GD.Print($"Terrain: mod \"{Path.GetFileName(mod)}\" adds or replaces {tiles} {kind} tiles" + (target.LastHidden > 0 ? $" and hides {target.LastHidden} finer ones beneath." : "."));
            }
        }

        return packs;
    }

    /// <summary>Chooses and positions this frame's tiles. Called by MapView after the view changes.</summary>
    public void Refresh()
    {
        if (_view == null) return;
        _frame++;
        long deadline = System.Diagnostics.Stopwatch.GetTimestamp()
                        + (long)(UploadBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        foreach (Layer layer in _layers)
        {
            layer.Cache.Upload(_frame, MaxUploadsPerFrame, deadline);
            layer.InUse.Clear();
        }

        SelectTiles();
        _blankThisFrame = 0;
        _fallbackThisFrame = 0;

        bool settled = _layers.All(l => !l.Cache.Busy);
        int used = 0;
        int deepest = 0;
        double viewLon = _view.LongitudeDeg;

        foreach (TileId id in _selected)
        {
            for (int i = 0; i < _layers.Count; i++) _windows[i] = Window(_layers[i], id, ref settled);

            // Longitude relative to the view. A tile crossing the far side of the world from the
            // view is drawn twice, once at each end of the flat map; the shader trims each copy.
            double west = WrapDegrees(id.West - viewLon);
            int copies = west + id.SizeDeg > 180.0 + 1e-9 ? 2 : 1;
            for (int copy = 0; copy < copies; copy++)
            {
                if (used >= MaxTilesDrawn) break;
                MeshInstance3D instance = Instance(used++);
                ArrayMesh mesh = id.Level >= DetailGridStartLevel ? _detailGrid : _grid;
                if (instance.Mesh != mesh) instance.Mesh = mesh;
                double copyWest = west - copy * 360.0;
                instance.SetInstanceShaderParameter(TileRectName, new Vector4(
                    (float)Mathf.DegToRad(copyWest),
                    (float)Mathf.DegToRad(id.South),
                    (float)Mathf.DegToRad(id.SizeDeg),
                    (float)Mathf.DegToRad(id.SizeDeg)));
                for (int i = 0; i < _layers.Count; i++) instance.SetInstanceShaderParameter(_layers[i].Uniform, _windows[i]);
                instance.SetInstanceShaderParameter(TileLevelName, (float)id.Level);
            }

            if (id.Level > deepest) deepest = id.Level;
        }

        for (int i = used; i < _pool.Count; i++) _pool[i].Visible = false;
        foreach (Layer layer in _layers) layer.PeakInUse = Math.Max(layer.PeakInUse, layer.InUse.Count);
        TilesDrawn = used;
        BlankTiles = _blankThisFrame;
        FallbackWindows = _fallbackThisFrame;
        DeepestLevelDrawn = deepest;
        Settled = settled;
    }

    /// <summary>
    /// Where a drawn tile reads one kind of data: (x offset, y offset, scale, texture layer).
    /// The tile's own if loaded, else a corner of the nearest loaded tile above it. Asks for
    /// whatever is missing.
    /// </summary>
    private Vector4 Window(Layer layer, TileId id, ref bool settled)
    {
        var none = new Vector4(0f, 0f, 1f, layer.Optional ? -1f : 0f);
        if (layer.Disabled) return none;
        TileId source = id;
        int found = -1;
        TileId? finestMissing = null, coarsestMissing = null;
        while (true)
        {
            bool exists = source.Level <= LevelCap(layer) && layer.Packs.Has(source);
            if (exists && layer.Cache.TryGetLayer(source, _frame, out int index))
            {
                found = index;
                break;
            }

            if (exists)
            {
                finestMissing ??= source;
                coarsestMissing = source;
            }

            if (source.Level == 0) break;
            source = source.Parent;
        }

        if (coarsestMissing.HasValue)
        {
            // Wanted but not loaded yet. Load the coarsest missing tile first so the picture
            // sharpens step by step, and the tile itself alongside it.
            layer.Cache.Request(coarsestMissing.Value);
            layer.Cache.Request(finestMissing.Value);
            settled = false;
        }

        if (found < 0)
        {
            // Nothing of this kind loaded for this place or anywhere above it: it draws blank.
            if (!layer.Optional && layer.Packs.TileCount > 0) _blankThisFrame++;
            return none;
        }

        // A stand-in only when a finer tile of this kind exists but hasn't arrived yet; where none
        // is stored, drawing the coarser one is the design, not a wait.
        if (finestMissing.HasValue) _fallbackThisFrame++;
        layer.InUse.Add(found);
        double scale = 1.0 / (1 << (id.Level - source.Level));
        return new Vector4(
            (float)((id.West - source.West) / source.SizeDeg * HeightTile.Intervals),
            (float)((id.South - source.South) / source.SizeDeg * HeightTile.Intervals),
            (float)scale,
            found);
    }


    private MeshInstance3D Instance(int index)
    {
        while (_pool.Count <= index)
        {
            float extent = 1e6f;
            var instance = new MeshInstance3D
            {
                Mesh = _grid,
                MaterialOverride = Material,
                // The shader moves every vertex, so the mesh's own bounds mean nothing.
                CustomAabb = new Aabb(Vector3.One * -extent, Vector3.One * extent * 2f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            AddChild(instance);
            _pool.Add(instance);
        }

        _pool[index].Visible = true;
        return _pool[index];
    }

    /// <summary>Real screen pixels per pixel of the 1600 x 900 frame (1 when SharpOnBigScreens is off).</summary>
    private double _screenScale = 1.0;

    private void SelectTiles()
    {
        Vector2 frame = GetViewport().GetVisibleRect().Size;
        _screenScale = SharpOnBigScreens && frame.Y > 0 ? GetWindow().Size.Y / (double)frame.Y : 1.0;
        _selected.Clear();
        _stack.Clear();
        _stack.Push(new TileId(0, 0, 0));
        _stack.Push(new TileId(0, 1, 0));
        int deepestAvailable = Math.Max(Math.Min(_deepestAvailable, MaxLevel), 2);

        while (_stack.Count > 0)
        {
            TileId id = _stack.Pop();
            if (!Measure(id, out double pixels, out double edge)) continue;
            // In fast loading, tiles towards the edge of the screen may look larger before they split.
            double limit = TilePixels * (FastLoading ? 1.0 + (FastEdgeFactor - 1.0) * SmoothStep(0.35, 1.0, edge) : 1.0);

            // Split while the tile looks too big, as long as finer heights, colour or water
            // exist below it. The top levels are always split so the flat map's curved edges
            // stay smooth.
            bool split = id.Level < deepestAvailable
                         && pixels > limit
                         && (id.Level < 2 || FinerBelow(id));
            if (split && _selected.Count + _stack.Count < MaxTilesDrawn)
            {
                for (int i = 0; i < 4; i++) _stack.Push(id.Child(i & 1, i >> 1));
            }
            else
            {
                _selected.Add(id);
            }
        }
    }

    private bool FinerBelow(TileId id)
    {
        foreach (Layer layer in _layers)
        {
            if (!layer.Disabled && id.Level < LevelCap(layer) && layer.Packs.MaxDetailLevelFor(id) > id.Level) return true;
        }

        return false;
    }

    /// <summary>
    /// Decides whether a tile can be seen and roughly how large it appears. Size is judged from
    /// the camera's distance to the nearest part of the tile, so tiles tilted away near the
    /// horizon stay coarse.
    /// </summary>
    /// <summary>For tests: follows the tiles containing a place down from level 0 the way
    /// SelectTiles does, and says where the place was dropped.</summary>
    public string ExplainPlace(double lat, double lon)
    {
        var id = new TileId(0, lon < 0 ? 0 : 1, 0);
        var text = new System.Text.StringBuilder();
        var p = _view.ProjectRelative(lat, WrapDegrees(lon - _view.LongitudeDeg));
        text.Append($"  the place itself projects to {p.X:0},{p.Y:0}, distance {p.Distance:0} km, facing={p.Facing}\n");
        while (true)
        {
            _explain = text;
            bool visible = Measure(id, out double pixels, out _);
            _explain = null;
            text.Append($"  {id} visible={visible} pixels={pixels:0}\n");
            if (!visible) return text.ToString();
            bool split = id.Level < Math.Max(Math.Min(_deepestAvailable, MaxLevel), 2) && pixels > TilePixels && (id.Level < 2 || FinerBelow(id));
            if (!split) return text.Append("  selected here\n").ToString();
            int cx = lon >= id.West + id.SizeDeg * 0.5 ? 1 : 0, cy = lat >= id.South + id.SizeDeg * 0.5 ? 1 : 0;
            id = id.Child(cx, cy);
        }
    }

    private System.Text.StringBuilder _explain;

    private bool Measure(TileId id, out double pixels, out double edge)
    {
        pixels = 0.0;
        edge = 1.0;
        Vector2 viewport = GetViewport().GetVisibleRect().Size;
        double marginX = viewport.X * 0.15, marginY = viewport.Y * 0.15;
        double viewLat = _view.LatitudeDeg;
        double west = WrapDegrees(id.West - _view.LongitudeDeg);
        int copies = west + id.SizeDeg > 180.0 + 1e-9 ? 2 : 1;
        bool visible = false;
        double nearest = double.MaxValue;

        for (int copy = 0; copy < copies; copy++)
        {
            // The part of this copy that lies on the map, in longitude relative to the view.
            double w = Math.Max(west - copy * 360.0, -180.0);
            double e = Math.Min(west - copy * 360.0 + id.SizeDeg, 180.0);
            if (e <= w) continue;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            bool anyFacing = false;

            void Consider(double lat, double dlon)
            {
                var (x, y, distance, facing) = _view.ProjectRelative(lat, dlon);
                // A point beyond the horizon still counts towards where the tile lands on screen.
                // A tile reaching over the horizon shows the strip between its near points and the
                // horizon, and that strip lies between where its near and far points project.
                // Leaving the far ones out wrongly dropped such tiles when the camera was tilted
                // and their near points happened to be off screen.
                if (facing)
                {
                    anyFacing = true;
                    if (distance < nearest) nearest = distance;
                }

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            // A 3 x 3 spread of points, plus the point of the tile closest to where the camera
            // is looking. Without that last one, a tile much larger than the screen could have
            // all nine points off screen and be wrongly skipped.
            for (int j = 0; j <= 2; j++)
            {
                for (int i = 0; i <= 2; i++) Consider(id.South + id.SizeDeg * j * 0.5, w + (e - w) * i * 0.5);
            }

            Consider(Math.Clamp(viewLat, id.South, id.North), Math.Clamp(0.0, w, e));

            _explain?.Append($"    copy {copy}: facing={anyFacing} x {minX:0}..{maxX:0} y {minY:0}..{maxY:0} (screen {viewport.X:0} x {viewport.Y:0})\n");
            if (!anyFacing) continue;
            if (maxX < -marginX || minX > viewport.X + marginX || maxY < -marginY || minY > viewport.Y + marginY) continue;
            visible = true;
            // How far from the middle of the screen the tile's nearest part is: 0 in the middle,
            // 1 at a corner.
            double cx = Math.Clamp(viewport.X * 0.5, minX, maxX) - viewport.X * 0.5;
            double cy = Math.Clamp(viewport.Y * 0.5, minY, maxY) - viewport.Y * 0.5;
            edge = Math.Min(edge, Math.Sqrt(cx * cx + cy * cy) / (0.5 * Math.Sqrt(viewport.X * viewport.X + viewport.Y * viewport.Y)));
        }

        if (!visible) return false;
        double tileKm = id.SizeDeg * 111.19;
        pixels = tileKm / Math.Max(nearest, 1e-3) * _view.PixelsPerUnitAtDistanceOne * (id.Level < SharpScreenMaxLevel ? _screenScale : 1.0);
        return true;
    }

    private static double WrapDegrees(double degrees)
    {
        degrees = (degrees + 180.0) % 360.0;
        if (degrees < 0.0) degrees += 360.0;
        return degrees - 180.0;
    }
}
