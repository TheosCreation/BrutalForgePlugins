using Brutal.Numerics;

namespace BrutalForge.Terrain;

public enum TerrainBrushMode
{
    Raise, Lower, Smooth, Flatten, Paint
}

/// <summary>Brush operations on a heightfield. Usable from the editor or an in-game level creator.</summary>
public static class TerrainSculpt
{
    /// <summary>Smooth falloff: 1 at the centre, 0 at the radius.</summary>
    public static float Falloff(float distance, float radius)
    {
        if (distance >= radius) return 0;
        var t = 1 - distance * distance / (radius * radius);
        return t * t;
    }

    /// <summary>Sample rectangle a brush can touch, or null when it misses the terrain.</summary>
    public static (int X0, int Z0, int X1, int Z1)? BrushSamples(TerrainHeightfield field, float2 center, float radius)
    {
        radius = Math.Max(.01f, radius);
        var lo = field.Grid(center.X - radius, center.Y - radius);
        var hi = field.Grid(center.X + radius, center.Y + radius);
        int x0 = Math.Max(0, (int)MathF.Floor(lo.X)), z0 = Math.Max(0, (int)MathF.Floor(lo.Y));
        int x1 = Math.Min(field.Resolution, (int)MathF.Ceiling(hi.X)), z1 = Math.Min(field.Resolution, (int)MathF.Ceiling(hi.Y));
        return x0 > x1 || z0 > z1 ? null : (x0, z0, x1, z1);
    }

    /// <summary>Applies one brush step centred on a local x/z point. Returns true when samples changed.</summary>
    /// <param name="strength">Height units per second for raise/lower; blend rate per second otherwise.</param>
    public static bool Apply(TerrainHeightfield field, TerrainBrushMode mode, float2 center, float radius, float strength, float deltaTime,
        float targetHeight = 0, float3 paintColor = default)
    {
        radius = Math.Max(.01f, radius);
        var amount = Math.Max(0, strength) * Math.Max(0, deltaTime);
        if (amount <= 0) return false;
        if (BrushSamples(field, center, radius) is not var (x0, z0, x1, z1)) return false;
        var source = mode == TerrainBrushMode.Smooth ? (float[])field.Heights.Clone() : field.Heights;
        if (mode == TerrainBrushMode.Paint) field.Colors ??= Enumerable.Repeat((byte)255, field.Side * field.Side * 3).ToArray();
        var changed = false;
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            var local = field.Local(x, z);
            var weight = Falloff(float2.Distance(new(local.X, local.Z), center), radius);
            if (weight <= 0) continue;
            var index = z * field.Side + x;
            switch (mode)
            {
                case TerrainBrushMode.Raise: field.Heights[index] += amount * weight; break;
                case TerrainBrushMode.Lower: field.Heights[index] -= amount * weight; break;
                case TerrainBrushMode.Flatten:
                    field.Heights[index] += (targetHeight - field.Heights[index]) * Math.Min(1, amount * weight);
                    break;
                case TerrainBrushMode.Smooth:
                {
                    float sum = 0; var count = 0;
                    for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, nz = z + dz;
                        if (nx < 0 || nz < 0 || nx > field.Resolution || nz > field.Resolution) continue;
                        sum += source[nz * field.Side + nx]; count++;
                    }
                    field.Heights[index] += (sum / count - source[index]) * Math.Min(1, amount * weight);
                    break;
                }
                case TerrainBrushMode.Paint:
                {
                    var blend = Math.Min(1, amount * weight);
                    for (var c = 0; c < 3; c++)
                    {
                        var target = Math.Clamp(paintColor[c], 0, 1) * 255;
                        var current = field.Colors![index * 3 + c];
                        field.Colors[index * 3 + c] = (byte)Math.Clamp(MathF.Round(current + (target - current) * blend), 0, 255);
                    }
                    break;
                }
            }
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Blends material <paramref name="layer"/> (0 = the terrain's base material) toward <paramref name="opacity"/> under the brush,
    /// with the smooth <see cref="Falloff"/>: each sample moves by <c>min(1, amount * falloff)</c> of the way, so repeated strokes
    /// settle at the opacity (50% stays 50%), and the edge stays soft. Other materials make room in proportion.
    /// Returns the changed sample rectangle, or null when nothing changed.
    /// </summary>
    /// <param name="amount">Blend rate times frame time; 1 or more jumps straight to the opacity at the brush centre.</param>
    /// <param name="layerCount">The terrain's layer count, so storage covers every layer it can paint.</param>
    public static (int X0, int Z0, int X1, int Z1)? PaintLayer(TerrainHeightfield field, float2 center, float radius, int layer, float opacity, float amount, int layerCount)
    {
        radius = Math.Max(.01f, radius);
        amount = Math.Max(0, amount);
        if (amount <= 0 || BrushSamples(field, center, radius) is not var (x0, z0, x1, z1)) return null;
        if (layer == 0 && field.Weights == null) return null;
        field.EnsureLayers(Math.Max(layer, layerCount));
        opacity = Math.Clamp(opacity, 0, 1);
        int minX = int.MaxValue, minZ = int.MaxValue, maxX = -1, maxZ = -1;
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            var local = field.Local(x, z);
            var blend = Math.Min(1, amount * Falloff(float2.Distance(new(local.X, local.Z), center), radius));
            if (blend <= 0) continue;
            var sample = z * field.Side + x;
            var current = field.Weight(sample, layer);
            if (!field.SetWeight(sample, layer, current + (opacity - current) * blend)) continue;
            (minX, minZ, maxX, maxZ) = (Math.Min(minX, x), Math.Min(minZ, z), Math.Max(maxX, x), Math.Max(maxZ, z));
        }
        return maxX < 0 ? null : (minX, minZ, maxX, maxZ);
    }

    /// <summary>Adds smooth value-noise hills, a quick starting point for open areas.</summary>
    public static void AddHills(TerrainHeightfield field, float height, float featureSize, int seed)
    {
        var random = new Random(seed);
        var lattice = new float[64 * 64];
        for (var i = 0; i < lattice.Length; i++) lattice[i] = (float)random.NextDouble() * 2 - 1;
        float Lattice(int x, int z) => lattice[(z & 63) * 64 + (x & 63)];
        float Smooth(float t) => t * t * (3 - 2 * t);
        float Noise(float x, float z)
        {
            int ix = (int)MathF.Floor(x), iz = (int)MathF.Floor(z);
            float tx = Smooth(x - ix), tz = Smooth(z - iz);
            var top = Lattice(ix, iz) + (Lattice(ix + 1, iz) - Lattice(ix, iz)) * tx;
            var bottom = Lattice(ix, iz + 1) + (Lattice(ix + 1, iz + 1) - Lattice(ix, iz + 1)) * tx;
            return top + (bottom - top) * tz;
        }
        var size = Math.Max(.01f, featureSize);
        for (var z = 0; z <= field.Resolution; z++)
        for (var x = 0; x <= field.Resolution; x++)
        {
            var p = field.Local(x, z);
            var value = Noise(p.X / size, p.Z / size) + .5f * Noise(p.X / size * 2 + 17, p.Z / size * 2 + 31);
            field.Heights[z * field.Side + x] += value * height / 1.5f;
        }
    }

    /// <summary>Rounds heights to multiples of <paramref name="step"/> for terraced, blocky shapes.</summary>
    public static void Terrace(TerrainHeightfield field, float step)
    {
        if (step <= 0) return;
        for (var i = 0; i < field.Heights.Length; i++) field.Heights[i] = MathF.Round(field.Heights[i] / step) * step;
    }
}
