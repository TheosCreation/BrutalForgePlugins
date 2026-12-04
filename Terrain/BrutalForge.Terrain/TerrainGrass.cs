using Brutal.Numerics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Terrain;

/// <summary>
/// Scatters grass blades over a terrain (<see cref="Terrain.GrassMaterial"/>): thin tapered blades, each three triangles,
/// with random height, lean and facing, placed the same way every load. Blades grow where the base material shows and
/// thin out with painted layer weight, so a painted dirt path stays bare with a soft fringe.
/// </summary>
/// <remarks>
/// Each blade's texture V runs 0 at the root to 1 at the tip, which the Native/Foliage shader uses to bend it in the wind.
/// Blades take the terrain's smooth normal so they shade like the ground they stand on, and its vertex colour, darkened
/// towards the root. The surface is split into the terrain's render chunks, so the renderer culls grass chunk by chunk.
/// </remarks>
public static class TerrainGrass
{
    /// <summary>Most blades one terrain grows; denser settings are thinned evenly to fit.</summary>
    public const int MaximumBlades = 400_000;
    /// <summary>Random draws <see cref="AddBlade"/> takes per blade.</summary>
    private const int BladeDraws = 7;

    /// <summary>The terrain's grass as one chunked, double-sided surface, or null when it grows none.</summary>
    public static MapSurface? Build(TerrainHeightfield field, Terrain terrain, float4x4 world, string material, string? entity)
    {
        var height = Finite(terrain.GrassHeight);
        var width = Finite(terrain.GrassWidth);
        var density = Finite(terrain.GrassDensity);
        if (density <= 0 || height <= 0 || width <= 0)
            return null;
        var cellArea = field.CellX * field.CellZ;
        var expected = density * cellArea * field.Resolution * field.Resolution;
        if (expected > MaximumBlades)
            density *= MaximumBlades / expected;
        var normalMatrix = float4x4.Invert(world, out var inverse) ? float4x4.Transpose(inverse) : float4x4.Identity;
        var vertices = new List<SceneVertex>();
        var indices = new List<uint>();
        var chunks = new List<SurfaceChunk>();
        var cells = TerrainHeightfield.ChunkCells;
        for (var cz = 0; cz < field.ChunksPerSide; cz++)
        for (var cx = 0; cx < field.ChunksPerSide; cx++)
        {
            int firstVertex = vertices.Count, firstIndex = indices.Count;
            for (var z = cz * cells; z < Math.Min(field.Resolution, (cz + 1) * cells); z++)
            for (var x = cx * cells; x < Math.Min(field.Resolution, (cx + 1) * cells); x++)
            {
                var random = new Random(HashCode.Combine(x, z, field.Resolution, 0x6a55));
                // Whole blades for the cell's area, plus one more by chance for the fraction.
                var wanted = density * cellArea;
                var count = (int)wanted + (random.NextSingle() < wanted - (int)wanted ? 1 : 0);
                for (var i = 0; i < count; i++)
                {
                    float fx = x + random.NextSingle(), fz = z + random.NextSingle();
                    // Thin out over painted layers; squared so the bare patch keeps a soft but short fringe.
                    var cover = Sample(field, fx, fz, static (f, sx, sz) => f.Weight(sz * f.Side + sx, 0));
                    if (random.NextSingle() >= cover * cover)
                    {
                        // Keep the random sequence in step so neighbouring blades do not move when paint changes.
                        for (var skip = 0; skip < BladeDraws; skip++) random.NextSingle();
                        continue;
                    }
                    var local = new float3(-field.Size.X * .5f + fx * field.CellX, 0, -field.Size.Y * .5f + fz * field.CellZ);
                    local.Y = field.HeightAt(local.X, local.Z);
                    var root = float3.Transform(local, world);
                    var normal = float3.Normalize(float3.TransformNormal(
                        float3.Normalize(Sample3(field, fx, fz, static (f, sx, sz) => f.SmoothNormal(sx, sz))), normalMatrix));
                    var colour = Sample3(field, fx, fz, static (f, sx, sz) => f.Color(sx, sz));
                    AddBlade(vertices, indices, root, normal, colour, height, width, random);
                }
            }
            if (vertices.Count > firstVertex)
                chunks.Add(new(cx, cz, firstVertex, vertices.Count - firstVertex, firstIndex, indices.Count - firstIndex));
        }
        if (vertices.Count == 0)
            return null;
        return new(material, vertices.ToArray(), indices.ToArray())
        {
            Entity = entity,
            DoubleSided = true,
            Chunks = chunks.ToArray(),
            CastShadows = BrutalForge.Runtime.Scenes.RendererShadowCasting.Off
        };
    }

    /// <summary>
    /// One blade: two root corners, two narrower middle corners and the tip, curving towards its lean. Takes
    /// <see cref="BladeDraws"/> random draws.
    /// </summary>
    private static void AddBlade(List<SceneVertex> vertices, List<uint> indices, float3 root, float3 normal, float3 colour,
        float height, float width, Random random)
    {
        var yaw = random.NextSingle() * MathF.Tau;
        var bladeHeight = height * (.55f + random.NextSingle() * .8f);
        var bladeWidth = width * (.7f + random.NextSingle() * .6f);
        var leanAngle = random.NextSingle() * MathF.Tau;
        var lean = new float3(MathF.Cos(leanAngle), 0, MathF.Sin(leanAngle)) * (bladeHeight * (.1f + random.NextSingle() * .35f));
        var shade = .85f + random.NextSingle() * .3f;
        var hue = (random.NextSingle() - .5f) * .12f;
        var tint = new float3(shade * (1 + hue), shade, shade * (1 - hue));
        var side = new float3(MathF.Cos(yaw), 0, MathF.Sin(yaw)) * (bladeWidth * .5f);
        var middle = root + float3.UnitY * (bladeHeight * .5f) + lean * .25f;
        var tip = root + float3.UnitY * bladeHeight + lean;
        // Darker at the root, as if shaded by the blades around it.
        float3 Colour(float t) => colour * tint * (.45f + .55f * t);
        var first = (uint)vertices.Count;
        vertices.Add(new(root - side, normal, new(0, 0), Colour(0)));
        vertices.Add(new(root + side, normal, new(1, 0), Colour(0)));
        vertices.Add(new(middle - side * .65f, normal, new(.1f, .5f), Colour(.5f)));
        vertices.Add(new(middle + side * .65f, normal, new(.9f, .5f), Colour(.5f)));
        vertices.Add(new(tip, normal, new(.5f, 1), Colour(1)));
        indices.AddRange([first, first + 1, first + 2, first + 1, first + 3, first + 2, first + 2, first + 3, first + 4]);
    }

    private static float Finite(float value) => float.IsFinite(value) ? value : 0;

    /// <summary>Bilinear blend of a per-sample value at fractional grid coordinates.</summary>
    private static float Sample(TerrainHeightfield field, float gx, float gz, Func<TerrainHeightfield, int, int, float> value)
    {
        int x = Math.Clamp((int)gx, 0, field.Resolution - 1), z = Math.Clamp((int)gz, 0, field.Resolution - 1);
        float tx = Math.Clamp(gx - x, 0, 1), tz = Math.Clamp(gz - z, 0, 1);
        var bottom = value(field, x, z) * (1 - tx) + value(field, x + 1, z) * tx;
        var top = value(field, x, z + 1) * (1 - tx) + value(field, x + 1, z + 1) * tx;
        return bottom * (1 - tz) + top * tz;
    }

    private static float3 Sample3(TerrainHeightfield field, float gx, float gz, Func<TerrainHeightfield, int, int, float3> value)
    {
        int x = Math.Clamp((int)gx, 0, field.Resolution - 1), z = Math.Clamp((int)gz, 0, field.Resolution - 1);
        float tx = Math.Clamp(gx - x, 0, 1), tz = Math.Clamp(gz - z, 0, 1);
        var bottom = value(field, x, z) * (1 - tx) + value(field, x + 1, z) * tx;
        var top = value(field, x, z + 1) * (1 - tx) + value(field, x + 1, z + 1) * tx;
        return bottom * (1 - tz) + top * tz;
    }
}
