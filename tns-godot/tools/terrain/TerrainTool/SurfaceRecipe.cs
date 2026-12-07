using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tns.Tools.Terrain;

/// <summary>
/// A surface recipe: how to paint the ground. Stored as JSON (comments allowed). Paths are
/// relative to the recipe file. See tools/terrain/README.md.
/// </summary>
public sealed class SurfaceRecipe
{
    public string Name { get; set; } = "Surface";

    /// <summary>Folder for the colour tiles (.tnsc).</summary>
    public string ColourOutput { get; set; }

    /// <summary>Folder for the water tiles (.tnsw).</summary>
    public string WaterOutput { get; set; }

    /// <summary>Folder for the land cover tiles (.tnsk) and the colour of each kind of ground.</summary>
    public string CoverOutput { get; set; }

    /// <summary>Folder for the detail tiles (.tnsr): the real colour of the ground relative to its kinds, see DetailBaker.</summary>
    public string DetailOutput { get; set; }

    /// <summary>
    /// A folder of sharper colour pictures for the detail, for parts of the world (see TiledPicture);
    /// the colour picture is used everywhere else. With 500 m pictures, set DetailMaxLevel to 8.
    /// </summary>
    public string DetailImages { get; set; }

    /// <summary>
    /// Use the sharper pictures (DetailImages) for every detail tile, down to DetailMaxLevel, even
    /// when OpenSquares or DetailFineSquares are set. Without it, those squares send the sharper
    /// pictures only below DetailMaxLevel, in the squares (the Blue Marble 500 m set-up).
    /// </summary>
    public bool DetailImagesEverywhere { get; set; }

    /// <summary>Deepest level of detail tiles. Level 6 is a sample every 1.2 km, about the colour picture's own resolution.</summary>
    public int DetailMaxLevel { get; set; } = 6;

    /// <summary>
    /// A file of 1 x 1 degree squares where the sharper pictures (DetailImages) are used, down to
    /// DetailFineMaxLevel. Without it, the sharper pictures are used everywhere at DetailMaxLevel.
    /// </summary>
    public string DetailFineSquares { get; set; }
    public int DetailFineMaxLevel { get; set; } = 8;

    /// <summary>
    /// A folder of finer light and dark within each kind of ground (Sentinel-2 at 1/750 degree, the land cover grid, as
    /// ratio bytes: 128 + 64 log2 ratio), multiplied into the detail below DetailMaxLevel down to
    /// DetailFineMaxLevel in the DetailFineSquares (DetailBaker.FineRatio). DetailImages stays the
    /// picture for every tile to DetailMaxLevel (with DetailImagesEverywhere).
    /// </summary>
    public string DetailFineImages { get; set; }

    /// <summary>At DetailFineMaxLevel, use the parent where the ground already has a texture.</summary>
    public bool DetailFineUntexturedOnly { get; set; }

    /// <summary>Folder of standard ground textures (&lt;kind&gt;.png), relative to the recipe.</summary>
    public string DetailGroundTextures { get; set; }

    /// A folder of mid-range light and dark within each kind (terrain s2mid: Sentinel-2's within-kind
    /// brightness over the detail picture's, 128 + 64 log2, 0 for no data), multiplied into the
    /// detail at DetailMaxLevel, fading out on steep ground between DetailMidSlopeStart and End.
    public string DetailMidImages { get; set; }
    public double DetailMidSlopeStart { get; set; } = 0.06;
    public double DetailMidSlopeEnd { get; set; } = 0.15;

    /// <summary>On slopes steeper than this (rise over run, at the tile's own spacing) the DetailFineImages fade, and are gone by DetailFineSlopeEnd.</summary>
    public double DetailFineSlopeStart { get; set; } = 0.1;
    public double DetailFineSlopeEnd { get; set; } = 0.3;

    /// <summary>
    /// A file of more squares that get the sharper detail, like DetailFineSquares: whole forest
    /// regions already partly listed, and gaps in the lists (make_fill_squares.ps1), so a uniform
    /// region does not change detail from one square to the next.
    /// </summary>
    public string DetailFillSquares { get; set; }

    /// <summary>A detail tile is stored where it changes the multiplier by more than this over more than DetailAreaKm2.</summary>
    public double DetailTolerance { get; set; } = 0.05;
    public double DetailAreaKm2 { get; set; } = 400;

    /// <summary>On slopes steeper than DetailSlopeStart (rise over run, at 1.2 km) the detail fades, and is gone by DetailSlopeEnd: there the picture shows its own shadows.</summary>
    public double DetailSlopeStart { get; set; } = 0.08;
    public double DetailSlopeEnd { get; set; } = 0.25;

    /// <summary>Folder of ESA WorldCover GeoTIFFs, all at the same resolution.</summary>
    public string LandCover { get; set; }

    /// <summary>
    /// A folder of edited WorldCover files made by "terrain era" (another year's lakes and
    /// reservoirs), each used in place of the file for the same square in LandCover.
    /// </summary>
    public string LandCoverEdits { get; set; }

    /// <summary>
    /// A repainted cover_colours.png (the measured colour of each kind of ground, as the bake
    /// writes it into the cover folder). The distant colour is baked from it and it replaces the
    /// atlas the game draws close up from, while the detail stays measured against the colours
    /// as they were: one edit changes what a kind of ground looks like at every zoom, pattern kept.
    /// Changed pixels are taken as edited over measured; untouched pixels change nothing.
    /// </summary>
    public string CoverColourEdits { get; set; }

    /// <summary>
    /// A folder of GeoTIFF water levels made by "terrain era", laid over the elevation where they
    /// have a value, so a refilled lake is coloured by its water level rather than its dry bed.
    /// </summary>
    public string ElevationEdits { get; set; }

    /// <summary>
    /// Folder of land cover files in the same form, used only where LandCover has no data: north
    /// of about 82.8 N, which Sentinel-2 (and so WorldCover) never sees (make_arctic_cover.ps1).
    /// </summary>
    public string LandCoverFill { get; set; }

    /// <summary>The Blue Marble pictures hold no real data north of this latitude (they are plain white), so the detail fades out just south of it.</summary>
    public double PictureNorthLimit { get; set; } = 80.0;

    /// <summary>A colour picture of the whole world in plain latitude/longitude (PNG), to measure each class's colour from.</summary>
    public string ColourImage { get; set; }

    /// <summary>Where the measured colours are kept between bakes. Delete it, or bake with --recolour, to measure again.</summary>
    public string ColourCache { get; set; }

    /// <summary>
    /// How much brighter than the forest over about 180 km the measured forest colour may be
    /// (ColourTable.Measure). 1.15 keeps Blue Marble's forest in cleared country (Rondônia) from
    /// coming out pale; 0 turns the limit off.
    /// </summary>
    public float ColourForestCap { get; set; } = 1.15f;

    /// <summary>Whole-world elevation, sea bed included, for the colour of the sea and for land with no land cover.</summary>
    public SourceSettings Elevation { get; set; }

    /// <summary>Deepest level of land cover tiles: how sharp coastlines, lakes, rivers, forests and fields get.</summary>
    public int MaxLevel { get; set; } = 9;

    /// <summary>
    /// The first level of land cover tiles. From here down the game draws each kind of ground
    /// with sharp edges; above it, from far away, it draws the blended colour and water tiles.
    /// </summary>
    public int CoverMinLevel { get; set; } = 7;

    /// <summary>A land cover tile is stored where it draws the kinds of land differently from the tile above over more than this much ground.</summary>
    public double CoverAreaKm2 { get; set; } = 20;

    /// <summary>Deepest level of land cover tiles in general.</summary>
    public int CoverMaxLevel { get; set; } = 8;

    /// <summary>
    /// A height pack. Where its heights are finer than CoverMaxLevel (the great mountain ranges),
    /// land cover goes as deep as they do, up to MaxLevel.
    /// </summary>
    public string CoverMatchHeights { get; set; }

    /// <summary>Height tiles this deep or coarser count as plains.</summary>
    public int CoverPlainsHeightLevel { get; set; } = 7;

    /// <summary>Outside the plains, land cover goes this many levels finer than the heights.</summary>
    public int CoverLevelsBeyondHeights { get; set; } = 1;

    /// <summary>Deepest level of the blended colour tiles. Normally one above CoverMinLevel.</summary>
    public int ColourMaxLevel { get; set; } = 6;

    /// <summary>
    /// A file of 1 x 1 degree squares of open ground that is not mountains (deserts, fields, grassland,
    /// shrub, tundra, wetland), where flat colour shows most: there the blended colour goes down to
    /// ColourOpenMaxLevel and the detail, from the sharper pictures, down to DetailFineMaxLevel, as
    /// in DetailFineSquares. Made by make_open_squares.ps1 from the bland survey.
    /// </summary>
    public string OpenSquares { get; set; }

    /// <summary>
    /// Even out the colour detail's middle band (about 5 to 100 km) where neither the terrain nor
    /// the land cover explains it: the seams between the satellite passes Blue Marble is stitched
    /// from, haze and smoke (DetailBaker.EvenOut).
    /// </summary>
    public bool DetailEvenOut { get; set; }

    /// <summary>A folder of hand-made fixes to the colour picture, laid over it (PicturePatches); the picture itself is never changed.</summary>
    public string PictureEdits { get; set; }

    /// <summary>Places whose colour detail is always kept whole, odd as it may look (DetailBaker.EvenOut).</summary>
    public List<DetailKeepPlace> DetailKeep { get; set; } = new();
    public int ColourOpenMaxLevel { get; set; } = 7;

    /// <summary>Deepest level of the water share tiles. Normally one above CoverMinLevel.</summary>
    public int WaterMaxLevel { get; set; } = 6;

    /// <summary>Levels 0 to this are always complete.</summary>
    public int FullLevel { get; set; } = 3;

    /// <summary>
    /// A colour tile is stored where it changes the land's colour by more than this (0-1 in each
    /// sRGB channel; 0.03 is about 8 of 255) over more than ColourAreaKm2 of ground.
    /// </summary>
    public double ColourTolerance { get; set; } = 0.03;
    public double ColourAreaKm2 { get; set; } = 150;

    /// <summary>JPEG quality of colour tiles, 1-100. 85 looks the same as lossless on the map at a tenth of the size.</summary>
    public int ColourQuality { get; set; } = 85;

    /// <summary>A water tile is stored where it moves the coast across more than this much ground.</summary>
    public double WaterAreaKm2 { get; set; } = 1.0;

    /// <summary>The water share is rounded to this many steps between land and water. 16 places the coast to within a sixteenth of a sample.</summary>
    public int WaterSteps { get; set; } = 16;

    /// <summary>Each class's colour is the average of the colour picture within about this distance.</summary>
    public double ColourRadiusKm { get; set; } = 30;

    /// <summary>Water whose surface is higher than this above the sea is a lake or river.</summary>
    public double LakeAboveM { get; set; } = 25;

    /// <summary>Sea this deep or deeper gets the darkest water tone.</summary>
    public double DeepestSeaM { get; set; } = 6000;

    /// <summary>
    /// Fixed colours for classes, replacing the measured ones everywhere: class name to sRGB 0-1,
    /// such as "built": [0.45, 0.43, 0.41]. Class names: tree, shrub, grass, crop, built, bare,
    /// snow, water, wetland, mangrove, moss.
    /// </summary>
    public Dictionary<string, double[]> ClassColours { get; set; } = new();

    [JsonIgnore] public string FilePath { get; private set; }

    public static SurfaceRecipe Load(string path)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        SurfaceRecipe recipe = JsonSerializer.Deserialize<SurfaceRecipe>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("The recipe file is empty.");
        recipe.FilePath = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(recipe.ColourOutput) || string.IsNullOrWhiteSpace(recipe.WaterOutput) || string.IsNullOrWhiteSpace(recipe.CoverOutput)
            || string.IsNullOrWhiteSpace(recipe.DetailOutput))
        {
            throw new InvalidDataException("A surface recipe needs \"coverOutput\", \"colourOutput\", \"waterOutput\" and \"detailOutput\" folders.");
        }

        if (string.IsNullOrWhiteSpace(recipe.LandCover)) throw new InvalidDataException("A surface recipe needs a \"landCover\" folder.");
        if (string.IsNullOrWhiteSpace(recipe.ColourImage)) throw new InvalidDataException("A surface recipe needs a \"colourImage\".");
        if (recipe.Elevation == null) throw new InvalidDataException("A surface recipe needs an \"elevation\" source.");
        recipe.CoverMinLevel = System.Math.Clamp(recipe.CoverMinLevel, 0, recipe.MaxLevel);
        recipe.ColourMaxLevel = System.Math.Min(recipe.ColourMaxLevel, recipe.MaxLevel);
        recipe.ColourOpenMaxLevel = System.Math.Clamp(recipe.ColourOpenMaxLevel, recipe.ColourMaxLevel, recipe.MaxLevel);
        recipe.WaterMaxLevel = System.Math.Min(recipe.WaterMaxLevel, recipe.MaxLevel);
        return recipe;
    }

    public string Resolve(string path) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FilePath)!, path));
}

/// <summary>A place whose colour detail is kept whole: a circle round a point.</summary>
public sealed class DetailKeepPlace
{
    public string Name { get; set; }

    /// <summary>[longitude, latitude].</summary>
    public double[] Point { get; set; }

    public double RadiusKm { get; set; } = 30;
}
