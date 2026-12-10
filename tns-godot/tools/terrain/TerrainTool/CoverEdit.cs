using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tns.Tools.Terrain;

/// <summary>
/// Gets an area's land cover ready to repaint, the one file a modder edits to change what is on
/// the ground:
///
///   terrain coveredit &lt;surface recipe&gt; W S E N
///
/// Copies the WorldCover files (3 x 3 degree GeoTIFFs, one byte a pixel) that cover the box from
/// the recipe's "landCover" into its "landCoverEdits" folder, leaving any copy already there
/// alone. Paint the copies with WorldCover's codes, then bake that area again:
///
///   terrain surface &lt;recipe&gt; --update W,S,E,N
///   terrain colourpack ...
///
/// The bake reads the edited copies in place of the originals and compares the two: where the
/// ground changed, the pattern is made again from nearby ground of the new kind (DetailBaker,
/// "The colour detail of changed places" in the README), the water follows the new water, and
/// the distant colour follows the new kinds. Nothing else needs touching.
/// </summary>
public static class CoverEdit
{
    private static readonly (byte Code, string Kind)[] Codes =
    {
        (10, "tree cover"), (20, "shrubland"), (30, "grassland"), (40, "cropland"), (50, "built-up"),
        (60, "bare or sparse"), (70, "snow and ice"), (80, "water"), (90, "wetland"), (95, "mangroves"), (100, "moss and lichen"),
    };

    public static int Run(SurfaceRecipe recipe, double west, double south, double east, double north)
    {
        if (string.IsNullOrWhiteSpace(recipe.LandCoverEdits))
            throw new InvalidDataException("The recipe has no \"landCoverEdits\" folder; add one (for example \"../../../../terrain-derived/worldcover_edits\").");
        if (west >= east || south >= north) throw new ArgumentException("The box is W S E N, west below east and south below north.");
        string source = recipe.Resolve(recipe.LandCover), edits = recipe.Resolve(recipe.LandCoverEdits);
        if (string.Equals(Path.GetFullPath(source).TrimEnd('\\', '/'), Path.GetFullPath(edits).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("\"landCoverEdits\" must be its own folder: the bake compares the edits with the originals.");

        Dictionary<(int, int), string> originals = LandCover.Scan(source).ToDictionary(f => f.Key, f => f.Path);
        Dictionary<(int, int), string> edited = Directory.Exists(edits)
            ? LandCover.Scan(edits).ToDictionary(f => f.Key, f => f.Path)
            : new Dictionary<(int, int), string>();
        Directory.CreateDirectory(edits);

        const int Span = LandCover.FileSpanDeg;
        int column0 = (int)Math.Floor((west + 180) / Span), column1 = (int)Math.Ceiling((east + 180) / Span) - 1;
        int row0 = (int)Math.Floor((south + 90) / Span), row1 = (int)Math.Ceiling((north + 90) / Span) - 1;
        int copied = 0, kept = 0, sea = 0;
        for (int row = row0; row <= row1; row++)
        {
            for (int column = column0; column <= column1; column++)
            {
                if (edited.TryGetValue((column, row), out string already))
                {
                    Console.WriteLine($"  {Path.GetFileName(already)}: already in the edits, left as it is");
                    kept++;
                }
                else if (originals.TryGetValue((column, row), out string original))
                {
                    string copy = Path.Combine(edits, Path.GetFileName(original));
                    File.Copy(original, copy);
                    Console.WriteLine($"  {Path.GetFileName(original)}: copied, ready to paint");
                    copied++;
                }
                else sea++;
            }
        }

        Console.WriteLine($"Land cover to edit in {edits}: {copied} copied, {kept} already there" + (sea > 0 ? $", {sea} squares of open sea (no file)" : ""));
        Console.WriteLine("Paint with these values (one byte a pixel, no blending):");
        foreach (var (code, kind) in Codes) Console.WriteLine($"  {code,3}  {kind}");
        Console.WriteLine($"Then bake the area again: terrain surface <recipe> --update {F(west)},{F(south)},{F(east)},{F(north)}");
        Console.WriteLine("and update the map's colour and detail packs: terrain colourpack <surface> <detail> <map folder> <cover>");
        return 0;
    }

    private static string F(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
