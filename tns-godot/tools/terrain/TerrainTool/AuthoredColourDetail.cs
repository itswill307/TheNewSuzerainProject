using System;
using System.IO;
using System.Linq;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>Brightness variation sampled from raw imagery inside mapped natural landforms.</summary>
internal sealed class AuthoredColourDetail
{
    public const int SourceLevel = 8;
    private const int Intervals = HeightTile.Intervals;
    private const double Step = 180.0 / ((1 << SourceLevel) * Intervals);
    private const int BackgroundRadius = 32; // about 10 km per blur pass
    private readonly Window[] _windows;

    public AuthoredColourDetail(IWorldPicture source, AuthoredPalette.DetailArea[] areas,
        AuthoredPalette.GroundMaterial[] formations, LandCover historical, LandCover modern)
    {
        if (modern.PixelsPerDegree != historical.PixelsPerDegree)
            throw new InvalidDataException("Historical and modern land cover must use the same sampling grid.");
        _windows = areas.Select(area => new Window(source, area,
            formations.Where(formation => area.ReferenceMaterials.Contains(formation.Name)).ToArray(),
            historical, modern)).ToArray();
    }

    public float Multiplier(double latitude, double longitude)
    {
        float strongest = 0, variation = 0;
        foreach (var window in _windows)
        {
            float weight = window.Area.Weight(latitude, longitude);
            if (weight <= strongest) continue;
            strongest = weight;
            variation = window.Sample(latitude, longitude) * weight;
        }
        return 1 + variation;
    }

    private sealed class Window
    {
        public AuthoredPalette.DetailArea Area { get; }
        private readonly int _west, _south, _width, _height;
        private readonly float[] _variation;

        public Window(IWorldPicture source, AuthoredPalette.DetailArea area, AuthoredPalette.GroundMaterial[] formations,
            LandCover historical, LandCover modern)
        {
            Area = area;
            double tileDegrees = Step * Intervals;
            double padding = (BackgroundRadius * 2 + 5) * Step;
            int x0 = Math.Max(0, (int)Math.Floor((area.Bounds[0] + 180 - padding) / tileDegrees));
            int x1 = Math.Min(TileId.ColumnsAt(SourceLevel), (int)Math.Ceiling((area.Bounds[2] + 180 + padding) / tileDegrees));
            int y0 = Math.Max(0, (int)Math.Floor((area.Bounds[1] + 90 - padding) / tileDegrees));
            int y1 = Math.Min(TileId.RowsAt(SourceLevel), (int)Math.Ceiling((area.Bounds[3] + 90 + padding) / tileDegrees));
            _west = x0 * Intervals;
            _south = y0 * Intervals;
            _width = (x1 - x0) * Intervals + 1;
            _height = (y1 - y0) * Intervals + 1;
            if ((long)_width * _height > 18_000_000)
                throw new InvalidDataException($"The detail area '{area.Name}' is too wide to filter at once. Split it into local areas.");
            var luminance = new float[_width * _height];
            // Use a single georeferenced grid across tile boundaries. The formation outlines
            // restrict where imagery can supply visible detail and where its mean is measured.
            var (bare, persistent) = BareConfidence(historical, modern);
            var formationWeight = new float[luminance.Length];
            var background = new float[luminance.Length];
            var weight = new float[luminance.Length];
            int sampled = 0;
            int excluded = 0;
            for (int y = 0; y < _height; y++)
            {
                double latitude = (_south + y) * Step - 90;
                for (int x = 0; x < _width; x++)
                {
                    int index = y * _width + x;
                    if (!persistent[index]) continue;
                    double longitude = (_west + x) * Step - 180;
                    float confidence = 0;
                    foreach (var formation in formations)
                        confidence = Math.Max(confidence, AuthoredPalette.FeatheredOutline(formation.Outline,
                            longitude, latitude, Math.Min(formation.FeatherKm, area.FeatherKm)));
                    if (confidence <= 0) continue;
                    float modernWeight = 0;
                    foreach (var exclusion in area.ReferenceExclusions)
                        modernWeight = Math.Max(modernWeight, exclusion.Weight(latitude, longitude));
                    if (modernWeight > 0) excluded++;
                    confidence *= 1 - modernWeight;
                    if (confidence <= 0) continue;
                    float light = RawLuminance(source, latitude, longitude);
                    if (light <= 0) continue;
                    sampled++;
                    formationWeight[index] = confidence;
                    luminance[index] = light;
                    weight[index] = confidence * bare[index];
                    background[index] = light * weight[index];
                }
            }
            if (sampled == 0) throw new InvalidDataException($"No raw imagery on eligible ground in '{area.Name}'.");

            // Remove the local mean so broad exposure and tint belong to the authored palette.
            for (int pass = 0; pass < 2; pass++)
            {
                Filters.BoxBlur(background, _width, _height, BackgroundRadius);
                Filters.BoxBlur(weight, _width, _height, BackgroundRadius);
            }
            Filters.BoxBlur(bare, _width, _height, 3);
            _variation = luminance;
            for (int i = 0; i < luminance.Length; i++)
            {
                if (formationWeight[i] == 0 || weight[i] < 0.05f)
                {
                    _variation[i] = 0;
                    continue;
                }
                float sustainedBare = Math.Clamp((bare[i] - 0.78f) / 0.20f, 0, 1);
                float mean = Math.Max(0.025f, background[i] / weight[i]);
                float relative = luminance[i] / mean - 1;
                _variation[i] = formationWeight[i] * sustainedBare * Math.Clamp(relative * area.Strength, -0.30f, 0.30f);
            }
            Console.WriteLine($"Raw imagery for {area.Name}: {sampled:N0} samples inside the natural formations.");
            if (area.ReferenceExclusions.Length > 0)
                Console.WriteLine($"  {excluded:N0} candidate samples excluded or feathered near later development.");
        }

        private static float RawLuminance(IWorldPicture source, double latitude, double longitude)
        {
            double x = (longitude + 180) * source.PerDegree - 0.5;
            double y = (90 - latitude) * source.PerDegree - 0.5;
            long ix = (long)Math.Floor(x), iy = (long)Math.Floor(y);
            float fx = (float)(x - ix), fy = (float)(y - iy);
            float a = At(ix, iy), b = At(ix + 1, iy), c = At(ix, iy + 1), d = At(ix + 1, iy + 1);
            if (Math.Min(Math.Min(a, b), Math.Min(c, d)) < 0) return 0;
            return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;

            float At(long column, long row)
            {
                if (!source.TryGet(column, row, out byte r, out byte g, out byte b)) return -1;
                var table = ColourTable.SrgbToLinear;
                return 0.2126f * table[r] + 0.7152f * table[g] + 0.0722f * table[b];
            }
        }

        private (float[] Confidence, bool[] Persistent) BareConfidence(LandCover historical, LandCover modern)
        {
            int perDegree = modern.PixelsPerDegree;
            int west = (int)Math.Floor(_west * Step * perDegree) - 2;
            int north = (int)Math.Floor((180 - (_south + _height - 1) * Step) * perDegree) - 2;
            int width = (int)Math.Ceiling((_width - 1) * Step * perDegree) + 6;
            int height = (int)Math.Ceiling((_height - 1) * Step * perDegree) + 6;
            var before = new byte[checked(width * height)];
            var now = new byte[before.Length];
            historical.Read(west, north, width, height, before);
            modern.Read(west, north, width, height, now);
            var bare = new float[_width * _height];
            var persistent = new bool[bare.Length];
            for (int y = 0; y < _height; y++)
            {
                int cy = (int)Math.Floor((180 - (_south + y) * Step) * perDegree) - north;
                for (int x = 0; x < _width; x++)
                {
                    int cx = (int)Math.Floor((_west + x) * Step * perDegree) - west;
                    int shared = 0;
                    for (int row = cy - 1; row <= cy + 1; row++)
                        for (int col = cx - 1; col <= cx + 1; col++)
                        {
                            int at = row * width + col;
                            if (before[at] == Cover.Bare && now[at] == Cover.Bare) shared++;
                        }
                    int index = y * _width + x;
                    int centre = cy * width + cx;
                    bare[index] = shared / 9f;
                    persistent[index] = before[centre] == Cover.Bare && now[centre] == Cover.Bare;
                }
            }
            return (bare, persistent);
        }

        public float Sample(double latitude, double longitude)
        {
            double x = (longitude + 180) / Step - _west;
            double y = (latitude + 90) / Step - _south;
            int ix = Math.Clamp((int)x, 0, _width - 2), iy = Math.Clamp((int)y, 0, _height - 2);
            float fx = (float)Math.Clamp(x - ix, 0, 1), fy = (float)Math.Clamp(y - iy, 0, 1);
            int at = iy * _width + ix;
            float low = _variation[at] * (1 - fx) + _variation[at + 1] * fx;
            float high = _variation[at + _width] * (1 - fx) + _variation[at + _width + 1] * fx;
            return low * (1 - fy) + high * fy;
        }
    }
}
