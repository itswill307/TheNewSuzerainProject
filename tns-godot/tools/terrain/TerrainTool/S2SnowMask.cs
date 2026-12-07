using System;

namespace Tns.Tools.Terrain;

/// <summary>Flags likely snow or ice in the WorldCover RGB composite, where bands are reflectance x 10000.</summary>
internal readonly record struct S2SnowMask(float GreenFloor, float BlueShare)
{
    public static S2SnowMask AtLatitude(float latitude)
    {
        float abs = Math.Abs(latitude);
        // At lower latitudes, require very bright blue-white pixels. The blue requirement protects
        // bright salt flats seen in the pilot. Further poleward, also accept darker neutral snow.
        float high = SmoothStep(40, 55, abs);
        float polar = SmoothStep(55, 67, abs);
        return new(5000f - 2200f * high - 800f * polar, 1.08f - 0.18f * high);
    }

    public bool Matches(float red, float green, float blue) =>
        green >= GreenFloor && blue >= BlueShare * Math.Max(red, green);

    private static float SmoothStep(float a, float b, float value)
    {
        float t = Math.Clamp((value - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
