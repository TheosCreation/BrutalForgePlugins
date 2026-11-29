using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Terrain;

/// <summary>
/// A sculptable heightfield centred on its entity. The grid is deliberately coarse:
/// a few metres per cell with per-vertex colour gives the low-poly PS1 look.
/// Heights and colours are stored in the scene so levels and workshop items stay self-contained.
/// </summary>
public sealed class Terrain : ComponentDocument
{
    public const string TypeId = "Engine.Terrain";
    public const int MinimumResolution = 2;
    public const int MaximumResolution = 256;

    /// <summary>Width (x) and length (z) in entity-local units.</summary>
    [JsonSerialization(Name = "size")]
    public float2 Size = new(64, 64);
    /// <summary>Cells per side. Changing it resamples the existing shape.</summary>
    [JsonSerialization(Name = "resolution")]
    public int Resolution = 32;
    /// <summary>Local units covered by one texture repeat.</summary>
    [JsonSerialization(Name = "textureScale")]
    public float TextureScale = 4;
    /// <summary>
    /// Texture coordinates from world position instead of the terrain's own: the textures of neighbouring terrains with
    /// the same scale line up, whatever their sizes and positions.
    /// </summary>
    [JsonSerialization(Name = "worldTexture")]
    public bool WorldTexture = false;
    /// <summary>Faceted normals per triangle instead of smooth Gouraud normals.</summary>
    [JsonSerialization(Name = "flatShading")]
    public bool FlatShading = false;
    /// <summary>Material of every cell not painted with a layer.</summary>
    [JsonSerialization(Name = "material")]
    public Material? Material = null;
    /// <summary>Extra materials blended over <see cref="Material"/> by painted weights: layer n uses entry n - 1. A terrain with layers draws at full detail.</summary>
    [JsonSerialization(Name = "layers")]
    public Material?[] Layers = [];
    /// <summary>
    /// Base64 layer weights: one byte holding the layer count L, then L bytes (0..255) per height sample, row-major by z.
    /// Whatever the layers leave of 1 shows <see cref="Material"/>. Empty means unpainted.
    /// </summary>
    [JsonSerialization(Name = "weights")]
    public string Weights = "";
    /// <summary>Legacy hard paint: one material slot byte per cell. Read when <see cref="Weights"/> is empty and replaced by it on the next paint.</summary>
    [JsonSerialization(Name = "paint")]
    public string Paint = "";
    [JsonSerialization(Name = "collider")]
    public bool Collider = true;
    /// <summary>Base64 little-endian float32 heights, row-major by z. Empty means flat.</summary>
    [JsonSerialization(Name = "heights")]
    public string Heights = "";
    /// <summary>Base64 RGB bytes per height sample. Empty means white.</summary>
    [JsonSerialization(Name = "colors")]
    public string Colors = "";
}
