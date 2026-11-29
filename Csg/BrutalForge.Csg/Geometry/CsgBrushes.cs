using Brutal.Numerics;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// Generates watertight CSG solids for the basic brush shapes used by the CSG
/// modeling tool. Boxes are exact; spheres and cylinders are tessellated.
/// </summary>
public static class CsgBrushes
{
    /// <summary>An axis-aligned box centered at <paramref name="center"/> with half extents.</summary>
    public static CsgSolid Box(float3 center, float3 halfExtents)
    {
        var vertices = new float3[8];
        for (var i = 0; i < 8; i++)
            vertices[i] = new(
                center.X + halfExtents.X * ((i & 1) == 0 ? -1 : 1),
                center.Y + halfExtents.Y * ((i & 2) == 0 ? -1 : 1),
                center.Z + halfExtents.Z * ((i & 4) == 0 ? -1 : 1));
        var faces = new[]
        {
            new[] { 0, 4, 6, 2 },
            new[] { 1, 3, 7, 5 },
            new[] { 0, 1, 5, 4 },
            new[] { 2, 6, 7, 3 },
            new[] { 0, 2, 3, 1 },
            new[] { 4, 5, 7, 6 }
        };
        var polygons = faces.Select(face => new CsgPolygon(face.Select(index => vertices[index]).ToArray())).ToList();
        return new CsgSolid(polygons);
    }

    /// <summary>A sphere centered at <paramref name="center"/>.</summary>
    public static CsgSolid Sphere(float3 center, float radius, int slices = 16, int stacks = 8)
    {
        var polygons = new List<CsgPolygon>();
        float3 Point(int slice, int stack)
        {
            var theta = slice / (float)slices * MathF.Tau;
            var phi = stack / (float)stacks * MathF.PI;
            var direction = new float3(
                MathF.Cos(theta) * MathF.Sin(phi),
                MathF.Cos(phi),
                MathF.Sin(theta) * MathF.Sin(phi));
            return center + direction * radius;
        }
        for (var i = 0; i < slices; i++)
        for (var j = 0; j < stacks; j++)
        {
            var ring = new List<float3>();
            ring.Add(Point(i, j));
            if (j > 0)
                ring.Add(Point(i + 1, j));
            if (j < stacks - 1)
                ring.Add(Point(i + 1, j + 1));
            ring.Add(Point(i, j + 1));
            polygons.Add(new CsgPolygon(ring.ToArray()));
        }
        return new CsgSolid(polygons);
    }

    /// <summary>A cylinder from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public static CsgSolid Cylinder(float3 start, float3 end, float radius, int slices = 16)
    {
        var ray = end - start;
        var axisZ = float3.Normalize(ray);
        var isY = MathF.Abs(axisZ.Y) > .5f;
        var axisX = float3.Normalize(float3.Cross(new float3(isY ? 1 : 0, isY ? 0 : 1, 0), axisZ));
        var axisY = float3.Cross(axisX, axisZ);
        var polygons = new List<CsgPolygon>();
        float3 Point(int slice, float stack)
        {
            var angle = slice / (float)slices * MathF.Tau;
            var outward = axisX * MathF.Cos(angle) + axisY * MathF.Sin(angle);
            return start + ray * stack + outward * radius;
        }
        for (var i = 0; i < slices; i++)
        {
            var t0 = i / (float)slices;
            var t1 = (i + 1) / (float)slices;
            polygons.Add(new CsgPolygon(new[] { start, Point(i, 0), Point(i + 1, 0) }));
            polygons.Add(new CsgPolygon(new[] { Point(i + 1, 0), Point(i, 0), Point(i, 1), Point(i + 1, 1) }));
            polygons.Add(new CsgPolygon(new[] { end, Point(i + 1, 1), Point(i, 1) }));
        }
        return new CsgSolid(polygons);
    }
}
