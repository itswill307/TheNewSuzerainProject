using System.IO.Compression;

namespace Tns.Tools.Terrain;

/// <summary>Settings shared by every bake.</summary>
public static class BakeSettings
{
    /// <summary>
    /// How hard zlib works on each tile. The smallest setting is the default, for the packs that
    /// get released; --quick uses zlib's normal one, for trying things out and for updates. Measured
    /// on 2026-11-18, the normal setting took 2 ms a land cover tile and 1 ms a water tile against
    /// 32 and 8 ms, for files 9% and 5% bigger, and for heights 8.5 ms against 175 ms, 4% bigger.
    /// The game reads both the same way.
    /// </summary>
    public static CompressionLevel Zlib = CompressionLevel.SmallestSize;
}
