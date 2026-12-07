using System;

namespace Tns.Tools.Terrain;

/// <summary>Reading the land cover as the surface bake sees it.</summary>
public static class CoverReading
{
    /// <summary>
    /// Reads a window of the land cover, taking the recipe's landCoverFill (the Arctic beyond
    /// WorldCover) where the main cover has nothing, as the surface bake does.
    /// </summary>
    public static void ReadFilled(LandCover cover, LandCover fill, long left, long top, int columns, int rows, byte[] classes)
    {
        cover.Read(left, top, columns, rows, classes);
        if (fill == null || Array.IndexOf(classes, Cover.Unknown) < 0) return;
        var filled = new byte[classes.Length];
        fill.Read(left, top, columns, rows, filled);
        for (int i = 0; i < classes.Length; i++)
            if (classes[i] == Cover.Unknown) classes[i] = filled[i];
    }

    /// <summary>The recipe's landCoverFill, or null.</summary>
    public static LandCover OpenFill(SurfaceRecipe recipe, LandCover cover)
    {
        if (string.IsNullOrWhiteSpace(recipe.LandCoverFill)) return null;
        var fill = new LandCover(recipe.Resolve(recipe.LandCoverFill), 256L << 20);
        if (fill.PixelsPerDegree != cover.PixelsPerDegree)
        {
            fill.Dispose();
            throw new System.IO.InvalidDataException($"landCoverFill is {fill.PixelsPerDegree} pixels per degree; it must match landCover ({cover.PixelsPerDegree}).");
        }

        return fill;
    }

    /// <summary>
    /// The kinds' colours as the game shows them: the measured table with the recipe's
    /// classColours and repainted cover_colours.png (coverColourEdits) applied, as the surface bake
    /// does.
    /// </summary>
    public static ColourTable Shown(SurfaceRecipe recipe, ColourTable measured)
    {
        foreach (var (name, rgb) in recipe.ClassColours)
        {
            int index = Array.IndexOf(Cover.Names, name.ToLowerInvariant());
            if (index < 0) throw new System.IO.InvalidDataException($"Unknown class \"{name}\" in classColours.");
            if (rgb is not { Length: 3 }) throw new System.IO.InvalidDataException($"classColours.{name} needs three numbers.");
            measured.SetEverywhere(index, rgb[0], rgb[1], rgb[2]);
        }

        if (string.IsNullOrWhiteSpace(recipe.CoverColourEdits)) return measured;
        byte[] edited = PngImage.ReadRgb(recipe.Resolve(recipe.CoverColourEdits), out _, out _);
        ColourTable shown = measured.WithAtlasEdits(edited, out int changed);
        Console.WriteLine($"  repainted colours: {recipe.CoverColourEdits}, {changed} pixels changed");
        return shown;
    }
}
