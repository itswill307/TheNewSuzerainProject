using System.Globalization;
using System.Linq;
using Godot;

namespace Tns.Map;

/// <summary>A place the number keys jump to; with a height, the view's height too (km).</summary>
public readonly record struct TestPlace(string Name, double LatitudeDeg, double LongitudeDeg, double? HeightKm = null);

/// <summary>
/// Places used to check the fold, from no distortion (equator) to the most (near the pole), on the
/// number keys 1-9. --places=Name:lat:lon[:km]|... puts others in their place, such as the places to
/// look at after a bake (the same form as the capture's --views).
/// </summary>
public static class TestPlaces
{
    public static readonly TestPlace[] All = FromCommandLine() ?? new TestPlace[]
    {
        new("Gulf of Guinea", 5.0, 5.0),
        new("Paris", 49.0, 2.0),
        new("Svalbard", 78.0, 16.0),
        new("Near north pole", 86.0, 0.0),
        new("Tierra del Fuego", -54.0, -68.0),
        // The two boxes baked to test the timeless colour (terrain-bakes/timeless_libya and timeless_rondonia).
        new("Libyan desert (Fezzan)", 25.5, 14.5),
        new("Rondonia", -11.0, -62.5),
    };

    private static TestPlace[] FromCommandLine()
    {
        string text = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--places="))?["--places=".Length..];
        if (string.IsNullOrWhiteSpace(text)) return null;
        var places = text.Split('|', System.StringSplitOptions.RemoveEmptyEntries).Select(place =>
        {
            string[] parts = place.Split(':');
            double Number(int i) => double.Parse(parts[i], CultureInfo.InvariantCulture);
            return new TestPlace(parts[0], Number(1), Number(2), parts.Length > 3 ? Number(3) : null);
        }).ToArray();
        GD.Print("Number keys: " + string.Join(", ", places.Select((p, i) => $"{i + 1} {p.Name}")));
        return places;
    }
}
