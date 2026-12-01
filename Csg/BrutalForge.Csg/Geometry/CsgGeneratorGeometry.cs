using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Geometry;

/// <summary>Geometry and editable control points for the architectural brush generators.</summary>
public static class CsgGeneratorGeometry
{
    /// <summary>Pillar rings as (relative radius, local height, 0), from base to capital.</summary>
    public static float3[] PillarProfile(CsgBrush brush, float3 size)
    {
        if (Valid(brush.GeneratorProfile, 2) && brush.GeneratorProfile.Zip(brush.GeneratorProfile.Skip(1)).All(p => p.First.Y < p.Second.Y))
            return brush.GeneratorProfile.Select(p => new float3(Math.Clamp(p.X, .05f, 4), p.Y * size.Y, 0)).ToArray();

        var bottom = Math.Clamp(Finite(brush.BaseHeight, .25f), 0, size.Y * .9f);
        var top = Math.Clamp(Finite(brush.CapitalHeight, .25f), 0, size.Y * .9f);
        var shaft = Math.Clamp(Finite(brush.ShaftScale, .7f), .1f, 1);
        var profile = new List<float3>();
        if (bottom > 0)
            profile.AddRange([new(1, -size.Y, 0), new(1, -size.Y + bottom * .55f, 0), new(shaft, -size.Y + bottom, 0)]);
        else
            profile.Add(new(shaft, -size.Y, 0));
        profile.Add(new(shaft, 0, 0));
        if (top > 0)
            profile.AddRange([new(shaft, size.Y - top, 0), new(1, size.Y - top * .45f, 0), new(1, size.Y, 0)]);
        else
            profile.Add(new(shaft, size.Y, 0));
        return [.. profile];
    }

    /// <summary>Normalized trim centerline or floor plan footprint.</summary>
    public static float3[] Path(CsgBrush brush) => brush.Shape == CsgBrushShape.FloorPlan
        ? Valid(brush.GeneratorPath, 3) ? brush.GeneratorPath : [new(-1, 0, -1), new(1, 0, -1), new(1, 0, 1), new(-1, 0, 1)]
        : Valid(brush.GeneratorPath, 2) ? brush.GeneratorPath : [new(0, 0, -1), new(0, 0, 0), new(1, 0, 0)];

    /// <summary>Normalized molding cross-section, ordered around its perimeter.</summary>
    public static float3[] TrimProfile(CsgBrush brush) => Valid(brush.GeneratorProfile, 3) ? brush.GeneratorProfile :
        [new(-1, -1, 0), new(1, -1, 0), new(1, -.35f, 0), new(.55f, 0, 0), new(.55f, .55f, 0), new(.25f, 1, 0), new(-1, 1, 0)];

    /// <summary>Normalized span and height of the roof from its first eave to its last.</summary>
    public static float3[] RoofProfile(CsgBrush brush) => Valid(brush.GeneratorProfile, 3) ? brush.GeneratorProfile :
        brush.RoofStyle == CsgRoofStyle.Shed ? [new(-1, -1, 0), new(0, 0, 0), new(1, 1, 0)] : [new(-1, -1, 0), new(0, 1, 0), new(1, -1, 0)];

    /// <summary>Clamps the bend so the inner edge of a stair remains wider than its turning radius requires.</summary>
    public static float StairBend(float3 size, float value) => CsgStairPath.Bend(size, value);

    /// <summary>Builds the trim or wall shape from its path and cross-section.</summary>
    public static CsgEditableMesh Sweep(CsgBrush brush, float3 size)
    {
        var floor = brush.Shape == CsgBrushShape.FloorPlan;
        var closed = floor || brush.ClosedPath;
        var path = Path(brush).Select(p => new float3(p.X * size.X, p.Y * size.Y, p.Z * size.Z)).ToArray();
        var shortest = float.MaxValue;
        for (var i = 0; i + 1 < path.Length || closed && i < path.Length; i++)
        {
            var step = path[(i + 1) % path.Length] - path[i];
            shortest = Math.Min(shortest, new float2(step.X, step.Z).Length());
        }
        if (shortest < .0001f || closed && path.Length < 3 || CrossesItself(path, closed))
            return new([], []);

        var width = Math.Max(.00001f, SweepHalfWidth(brush, path));
        var profile = floor ? [new float3(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)] : TrimProfile(brush);
        var mesh = new CsgEditableMesh([], []);
        var count = profile.Length;
        var segments = closed ? path.Length : path.Length - 1;
        for (var i = 0; i < path.Length; i++)
        {
            var offset = SweepOffset(path, i, closed) * width;
            foreach (var point in profile)
                mesh.Vertices.Add(path[i] + offset * point.X + float3.UnitY * (point.Y * size.Y));
        }
        for (var i = 0; i < segments; i++)
        {
            var j = (i + 1) % path.Length;
            for (var p = 0; p < count; p++)
            {
                var q = (p + 1) % count;
                int a = i * count + p, b = i * count + q, c = j * count + q, d = j * count + p;
                // Keep sloping or mitered profile faces planar for CSG.
                mesh.Faces.Add([a, b, c]);
                mesh.Faces.Add([a, c, d]);
            }
        }
        if (!closed)
        {
            mesh.Faces.Add(Enumerable.Range(0, count).Reverse().ToArray());
            mesh.Faces.Add(Enumerable.Range(segments * count, count).ToArray());
        }
        return CsgShapes.Finish(mesh);
    }

    private static bool CrossesItself(float3[] path, bool closed)
    {
        var segments = closed ? path.Length : path.Length - 1;
        for (var i = 0; i < segments; i++)
        for (var j = i + 2; j < segments; j++)
        {
            if (closed && i == 0 && j == segments - 1) continue;
            var a = path[i];
            var b = path[i + 1];
            var c = path[j];
            var d = path[(j + 1) % path.Length];
            if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X)
                || Math.Max(a.Z, b.Z) < Math.Min(c.Z, d.Z) || Math.Max(c.Z, d.Z) < Math.Min(a.Z, b.Z))
                continue;
            if (Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0)
                return true;
        }
        return false;

        static float Side(float3 a, float3 b, float3 p) => (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);
    }

    /// <summary>Horizontal profile axis at a path station, including its miter scale.</summary>
    public static float3 SweepOffset(IReadOnlyList<float3> path, int index, bool closed)
    {
        var i = index;
        var n = path.Count;
        float3 Normal(int a, int b)
        {
            var d = path[b] - path[a];
            var length = new float2(d.X, d.Z).Length();
            return length > 1e-5f ? new(d.Z / length, 0, -d.X / length) : float3.UnitX;
        }
        if (!closed && i == 0) return Normal(0, 1);
        if (!closed && i == n - 1) return Normal(n - 2, n - 1);
        var before = Normal((i + n - 1) % n, i);
        var after = Normal(i, (i + 1) % n);
        return (before + after) / Math.Max(.5f, 1 + float3.Dot(before, after));
    }

    /// <summary>Width from profile origin to its nominal edge, limited by the closest path stations.</summary>
    public static float SweepHalfWidth(CsgBrush brush, IReadOnlyList<float3> path)
    {
        var shortest = float.MaxValue;
        var segments = brush.ClosedPath || brush.Shape == CsgBrushShape.FloorPlan ? path.Count : path.Count - 1;
        for (var i = 0; i < segments; i++)
        {
            var d = path[(i + 1) % path.Count] - path[i];
            shortest = Math.Min(shortest, new float2(d.X, d.Z).Length());
        }
        return Math.Clamp(Finite(brush.Thickness, .25f) * .5f, 0, shortest * .2f);
    }

    /// <summary>Builds a gable, hip or shed with an optional intersecting perpendicular wing.</summary>
    public static CsgEditableMesh Roof(CsgBrush brush, float3 size, bool preview = false)
    {
        var alongX = size.X >= size.Z;
        var (length, span) = alongX ? (size.X, size.Z) : (size.Z, size.X);
        var profile = RoofProfile(brush);
        var custom = Valid(brush.GeneratorProfile, 3);
        var style = brush.RoofStyle;
        if (!custom && brush.RoofWing.Z == 0)
            return CsgShapes.Roof(size, style);

        float3 Place(float along, float y, float across) => alongX ? new(along, y, across) : new(across, y, along);
        var main = Section(length, span, style, (p, along) => Place(along, p.Y, p.X));
        var wing = brush.RoofWing;
        if (!float.IsFinite(wing.X) || !float.IsFinite(wing.Y) || !float.IsFinite(wing.Z) || Math.Abs(wing.Z) < .05f)
            return main;
        var wingSpan = length * Math.Clamp(wing.Y, .1f, .85f);
        var position = Math.Clamp(wing.X, -.95f, .95f) * (length - wingSpan);
        var reach = Math.Clamp(wing.Z, -4, 4) * span;
        var end = MathF.CopySign(span + MathF.Abs(reach), reach);
        var wingLength = MathF.Abs(end) * .5f;
        var perpendicular = Section(wingLength, wingSpan, style, (p, along) => Place(position + p.X, p.Y, along + end * .5f));
        if (!preview)
            return CsgManifold.UnionMesh(main, perpendicular) ?? main;
        var first = main.Vertices.Count;
        main.Vertices.AddRange(perpendicular.Vertices);
        main.Faces.AddRange(perpendicular.Faces.Select(face => face.Select(index => index + first).ToArray()));
        return main;

        CsgEditableMesh Section(float a, float b, CsgRoofStyle type, Func<float2, float, float3> place)
        {
            var section = profile.Select(p => new float2(p.X * b, p.Y * size.Y)).ToList();
            // A thin plate at the eave closes the profiled and winged roof and joins the overlapping volumes.
            var bottom = -size.Y - Math.Max(.001f, size.Y * .05f);
            section.Add(new(section[^1].X, bottom));
            section.Add(new(section[0].X, bottom));
            return CsgShapes.Extrude(section, -a, a, (p, w) =>
            {
                if (type == CsgRoofStyle.Hip)
                {
                    var rise = (p.Y / size.Y + 1) * .5f;
                    w *= 1 - Math.Min(.999f, b / a) * rise;
                }
                return place(p, w);
            });
        }
    }

    private static bool Valid(float3[] points, int min) => points is { Length: <= 64 } && points.Length >= min
        && points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z));
    private static float Finite(float value, float fallback) => float.IsFinite(value) ? value : fallback;
}
