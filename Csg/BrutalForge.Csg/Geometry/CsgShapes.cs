using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// Closed editable meshes for the generated brush shapes (wedge, cone, arch, pipe, pillar, roof, curved stairs), after the
/// ProBuilder Tools generators. Each shape fills the brush's <see cref="CsgBrush.Size"/> box (half extents), so the brush's
/// face handles resize it, and is wound outward so it enters booleans as a solid.
/// </summary>
public static class CsgShapes
{
    /// <summary>The brush's shape as an editable mesh centred on the brush centre.</summary>
    public static CsgEditableMesh Build(CsgBrush brush)
    {
        var size = float3.Max(Finite(brush.Size, new(1)), new(.0005f));
        var sides = Math.Clamp(brush.Sides, 3, 64);
        return brush.Shape switch
        {
            CsgBrushShape.Wedge => Wedge(size),
            CsgBrushShape.Cone => Cone(size, sides),
            CsgBrushShape.Arch => Arch(size, sides, brush.Thickness, brush.Angle),
            CsgBrushShape.Pipe => Pipe(size, sides, brush.Thickness),
            CsgBrushShape.Pillar => Pillar(size, sides, brush.BaseHeight, brush.CapitalHeight, brush.ShaftScale),
            CsgBrushShape.Roof => Roof(size, brush.RoofStyle),
            CsgBrushShape.CurvedStairs => CurvedStairs(size, brush.StepCount, brush.InnerRadius, brush.Angle, brush.Clockwise, brush.Filled, brush.Thickness),
            _ => CsgEditableMesh.FromShape(brush.Shape == CsgBrushShape.Mesh ? CsgBrushShape.Box : brush.Shape, size, brush.StepCount)
        };
    }

    /// <summary>A ramp rising along +Z: full height at +Z, nothing at -Z.</summary>
    public static CsgEditableMesh Wedge(float3 size)
        => Extrude([new(-size.Z, -size.Y), new(size.Z, -size.Y), new(size.Z, size.Y)], -size.X, size.X, (p, w) => new(w, p.Y, p.X));

    /// <summary>A cone with its apex at the top centre. Its flats face the box sides, so 4 sides make a pyramid filling the box.</summary>
    public static CsgEditableMesh Cone(float3 size, int sides)
        => Lathe([(1, -size.Y), (0, size.Y)], size, sides);

    /// <summary>
    /// A band <paramref name="thickness"/> thick along an elliptical arc centred on the bottom of the box, sweeping
    /// <paramref name="angle"/> degrees (10-180) symmetrically about the top; 180 spans the box's full width and height.
    /// </summary>
    public static CsgEditableMesh Arch(float3 size, int segments, float thickness, float angle)
    {
        var sweep = Math.Clamp(Finite(angle, 180), 10, 180) * MathF.PI / 180;
        var outer = new float2(size.X, size.Y * 2);
        var band = Math.Clamp(Finite(thickness, .25f), .001f, Math.Min(outer.X, outer.Y) * .95f);
        var inner = outer - new float2(band);
        var start = MathF.PI / 2 - sweep / 2;
        var outline = new List<float2>();
        for (var i = 0; i <= segments; i++)
            outline.Add(Arc(outer, start + sweep * i / segments));
        for (var i = segments; i >= 0; i--)
            outline.Add(Arc(inner, start + sweep * i / segments));
        return Extrude(outline, -size.Z, size.Z, (p, w) => new(p.X, p.Y, w));
        float2 Arc(float2 radii, float theta) => new(MathF.Cos(theta) * radii.X, -size.Y + MathF.Sin(theta) * radii.Y);
    }

    /// <summary>A tube along Y with walls <paramref name="thickness"/> thick (clamped inside the radius).</summary>
    public static CsgEditableMesh Pipe(float3 size, int sides, float thickness)
    {
        var wall = Math.Clamp(Finite(thickness, .25f), .001f, Math.Min(size.X, size.Z) * .95f);
        var outer = Ring(size.X, size.Z, sides);
        var inner = Ring(size.X - wall, size.Z - wall, sides);
        var vertices = new List<float3>();
        foreach (var y in new[] { -size.Y, size.Y })
        {
            foreach (var p in outer) vertices.Add(new(p.X, y, p.Y));
            foreach (var p in inner) vertices.Add(new(p.X, y, p.Y));
        }
        int Outer(int level, int i) => level * sides * 2 + (i % sides);
        int Inner(int level, int i) => level * sides * 2 + sides + (i % sides);
        var mesh = new CsgEditableMesh(vertices, []);
        for (var i = 0; i < sides; i++)
        {
            mesh.Faces.Add([Outer(0, i), Outer(0, i + 1), Outer(1, i + 1), Outer(1, i)]);
            mesh.Faces.Add([Inner(0, i + 1), Inner(0, i), Inner(1, i), Inner(1, i + 1)]);
            mesh.Faces.Add([Outer(1, i), Outer(1, i + 1), Inner(1, i + 1), Inner(1, i)]);
            mesh.Faces.Add([Outer(0, i + 1), Outer(0, i), Inner(0, i), Inner(0, i + 1)]);
        }
        return Finish(mesh);
    }

    /// <summary>
    /// A pillar: a base and capital as wide as the box with chamfers into a shaft <paramref name="shaftScale"/> as wide.
    /// Heights are in brush units and leave at least a tenth of the pillar for the shaft.
    /// </summary>
    public static CsgEditableMesh Pillar(float3 size, int sides, float baseHeight, float capitalHeight, float shaftScale)
    {
        var height = size.Y * 2;
        var bottom = Math.Clamp(Finite(baseHeight, .25f), 0, height * .45f);
        var top = Math.Clamp(Finite(capitalHeight, .25f), 0, height * .45f);
        var shaft = Math.Clamp(Finite(shaftScale, .7f), .1f, 1);
        var profile = new List<(float Radius, float Y)>();
        if (bottom > 0)
            profile.AddRange([(1, -size.Y), (1, -size.Y + bottom * .55f), (shaft, -size.Y + bottom)]);
        else
            profile.Add((shaft, -size.Y));
        if (top > 0)
            profile.AddRange([(shaft, size.Y - top), (1, size.Y - top * .45f), (1, size.Y)]);
        else
            profile.Add((shaft, size.Y));
        return Lathe(profile, size, sides);
    }

    /// <summary>A roof from the eaves (bottom of the box) to the ridge (top): gable and hip ridges run along the longer of X and Z.</summary>
    public static CsgEditableMesh Roof(float3 size, CsgRoofStyle style)
    {
        if (style == CsgRoofStyle.Shed)
            return Wedge(size);
        var alongX = size.X >= size.Z;
        // Built with the ridge along X (length a, half span b), then turned onto Z when Z is longer.
        var (a, b) = alongX ? (size.X, size.Z) : (size.Z, size.X);
        float3 Place(float x, float y, float z) => alongX ? new(x, y, z) : new(z, y, x);
        if (style == CsgRoofStyle.Gable)
            return Extrude([new(-b, -size.Y), new(b, -size.Y), new(0, size.Y)], -a, a, (p, w) => Place(w, p.Y, p.X));
        var ridge = a - b;
        var vertices = new List<float3>
        {
            Place(-a, -size.Y, -b), Place(a, -size.Y, -b), Place(a, -size.Y, b), Place(-a, -size.Y, b)
        };
        var mesh = new CsgEditableMesh(vertices, []);
        if (ridge < 1e-4f)
        {
            // Square footprint: a pyramid.
            vertices.Add(Place(0, size.Y, 0));
            AddOutward(mesh, [0, 1, 2, 3]);
            for (var i = 0; i < 4; i++) AddOutward(mesh, [i, (i + 1) % 4, 4]);
            return Finish(mesh);
        }
        vertices.Add(Place(-ridge, size.Y, 0));
        vertices.Add(Place(ridge, size.Y, 0));
        AddOutward(mesh, [0, 1, 2, 3]);
        AddOutward(mesh, [0, 1, 5, 4]);
        AddOutward(mesh, [3, 2, 5, 4]);
        AddOutward(mesh, [0, 3, 4]);
        AddOutward(mesh, [1, 2, 5]);
        return Finish(mesh);
    }

    /// <summary>
    /// Stairs winding around Y from the -Z side, <paramref name="stepCount"/> steps over <paramref name="angle"/> degrees,
    /// rising from the bottom of the box to its top, between <paramref name="innerRadius"/> and the box's X/Z radius.
    /// Filled stairs reach down to the bottom (up to 350 degrees); otherwise each step is a separate tread
    /// <paramref name="thickness"/> deep, so the stairs can wind past a full turn.
    /// </summary>
    public static CsgEditableMesh CurvedStairs(float3 size, int stepCount, float innerRadius, float angle, bool clockwise, bool filled, float thickness)
    {
        var steps = Math.Clamp(stepCount, 1, 256);
        var turn = Math.Clamp(Finite(angle, 180), 10, filled ? 350 : 1440) * MathF.PI / 180;
        var inner = Math.Clamp(Finite(innerRadius, .5f) / Math.Max(size.X, 1e-4f), .02f, .95f);
        // With x = cos and z = sin, a growing angle turns clockwise seen from above.
        var direction = clockwise ? 1 : -1;
        var rise = size.Y * 2 / steps;
        float Theta(int j) => -MathF.PI / 2 + direction * turn * j / steps;
        float Top(int k) => -size.Y + rise * (k + 1);
        var mesh = new CsgEditableMesh([], []);
        var lookup = new Dictionary<(int Side, int Boundary, float Y), int>();
        int V(int side, int boundary, float y)
        {
            if (lookup.TryGetValue((side, boundary, y), out var index)) return index;
            var radius = side == 0 ? inner : 1;
            var theta = Theta(boundary);
            lookup[(side, boundary, y)] = index = mesh.Vertices.Count;
            mesh.Vertices.Add(new(MathF.Cos(theta) * radius * size.X, y, MathF.Sin(theta) * radius * size.Z));
            return index;
        }
        // Faces are wound in (step, height, radius) parameter space as a union of boxes; Finish turns them outward.
        if (filled)
        {
            var bottom = -size.Y;
            for (var k = 0; k < steps; k++)
            {
                var top = Top(k);
                mesh.Faces.Add([V(0, k, top), V(1, k, top), V(1, k + 1, top), V(0, k + 1, top)]);
                mesh.Faces.Add([V(0, k, bottom), V(0, k + 1, bottom), V(1, k + 1, bottom), V(1, k, bottom)]);
                // Walls carry the lower step's top as an extra vertex on their left edge, so neighbouring walls share edges.
                var outer = new List<int> { V(1, k, bottom), V(1, k + 1, bottom), V(1, k + 1, top), V(1, k, top) };
                var innerWall = new List<int> { V(0, k, bottom) };
                if (k > 0)
                {
                    outer.Add(V(1, k, Top(k - 1)));
                    innerWall.Add(V(0, k, Top(k - 1)));
                }
                innerWall.AddRange([V(0, k, top), V(0, k + 1, top), V(0, k + 1, bottom)]);
                mesh.Faces.Add([.. outer]);
                mesh.Faces.Add([.. innerWall]);
                if (k > 0)
                    mesh.Faces.Add([V(0, k, Top(k - 1)), V(1, k, Top(k - 1)), V(1, k, top), V(0, k, top)]);
            }
            mesh.Faces.Add([V(0, 0, bottom), V(1, 0, bottom), V(1, 0, Top(0)), V(0, 0, Top(0))]);
            mesh.Faces.Add([V(0, steps, bottom), V(0, steps, Top(steps - 1)), V(1, steps, Top(steps - 1)), V(1, steps, bottom)]);
            return Finish(mesh);
        }
        var depth = Math.Clamp(Finite(thickness, .25f), .001f, rise * .9f);
        for (var k = 0; k < steps; k++)
        {
            // Floating treads never touch, so each is its own closed block.
            var top = Top(k);
            var under = top - depth;
            int B(int side, int boundary, bool high)
            {
                var theta = Theta(boundary);
                var radius = side == 0 ? inner : 1;
                mesh.Vertices.Add(new(MathF.Cos(theta) * radius * size.X, high ? top : under, MathF.Sin(theta) * radius * size.Z));
                return mesh.Vertices.Count - 1;
            }
            int i0b = B(0, k, false), i1b = B(1, k, false), i0t = B(0, k, true), i1t = B(1, k, true);
            int j0b = B(0, k + 1, false), j1b = B(1, k + 1, false), j0t = B(0, k + 1, true), j1t = B(1, k + 1, true);
            mesh.Faces.Add([i0t, i1t, j1t, j0t]);
            mesh.Faces.Add([i0b, j0b, j1b, i1b]);
            mesh.Faces.Add([i1b, j1b, j1t, i1t]);
            mesh.Faces.Add([i0b, i0t, j0t, j0b]);
            mesh.Faces.Add([i0b, i1b, i1t, i0t]);
            mesh.Faces.Add([j0b, j0t, j1t, j1b]);
        }
        return Finish(mesh);
    }

    // ---------------------------------------------------------------- builders

    /// <summary>
    /// Extrudes a simple 2D outline between <paramref name="w0"/> and <paramref name="w1"/>; <paramref name="place"/> maps an
    /// outline point and depth into brush space.
    /// </summary>
    public static CsgEditableMesh Extrude(IReadOnlyList<float2> outline, float w0, float w1, Func<float2, float, float3> place)
    {
        var points = outline.ToList();
        var area = 0f;
        for (var i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (area < 0) points.Reverse();
        var n = points.Count;
        var vertices = points.Select(p => place(p, w0)).Concat(points.Select(p => place(p, w1))).ToList();
        var mesh = new CsgEditableMesh(vertices, []);
        mesh.Faces.Add(Enumerable.Range(0, n).Reverse().ToArray());
        mesh.Faces.Add(Enumerable.Range(n, n).ToArray());
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            mesh.Faces.Add([i, j, n + j, n + i]);
        }
        return Finish(mesh);
    }

    /// <summary>
    /// Spins a profile of (radius, y) points around Y. Radius 1 reaches the box sides: the flats face X and Z, so a multiple
    /// of 4 sides fills the box exactly. A zero radius closes the end to a point.
    /// </summary>
    public static CsgEditableMesh Lathe(IReadOnlyList<(float Radius, float Y)> profile, float3 size, int sides)
    {
        var mesh = new CsgEditableMesh([], []);
        var rings = new List<int[]>();
        foreach (var (radius, y) in profile)
        {
            if (radius <= 1e-6f)
            {
                rings.Add([mesh.Vertices.Count]);
                mesh.Vertices.Add(new(0, y, 0));
                continue;
            }
            var ring = new int[sides];
            var points = Ring(size.X * radius, size.Z * radius, sides);
            for (var i = 0; i < sides; i++)
            {
                ring[i] = mesh.Vertices.Count;
                mesh.Vertices.Add(new(points[i].X, y, points[i].Y));
            }
            rings.Add(ring);
        }
        for (var k = 0; k + 1 < rings.Count; k++)
        {
            var low = rings[k];
            var high = rings[k + 1];
            if (low.Length == 1 && high.Length == 1) continue;
            for (var i = 0; i < sides; i++)
            {
                var j = (i + 1) % sides;
                if (low.Length == 1) mesh.Faces.Add([low[0], high[j], high[i]]);
                else if (high.Length == 1) mesh.Faces.Add([low[i], low[j], high[0]]);
                else mesh.Faces.Add([low[i], low[j], high[j], high[i]]);
            }
        }
        if (rings[0].Length > 1) mesh.Faces.Add(rings[0].Reverse().ToArray());
        if (rings[^1].Length > 1) mesh.Faces.Add(rings[^1]);
        return Finish(mesh);
    }

    /// <summary>
    /// A regular polygon (x, z) stretched to span exactly ±<paramref name="rx"/> and ±<paramref name="rz"/>. With a multiple of
    /// 4 sides its flats face X and Z (4 is a square); other counts are centred on their bounds (3 is a triangle filling the box).
    /// </summary>
    private static float2[] Ring(float rx, float rz, int sides)
    {
        var points = new float2[sides];
        for (var i = 0; i < sides; i++)
        {
            var theta = MathF.PI / sides + MathF.Tau * i / sides;
            points[i] = new(MathF.Cos(theta), MathF.Sin(theta));
        }
        var min = points.Aggregate(float2.Min);
        var max = points.Aggregate(float2.Max);
        var centre = (min + max) * .5f;
        var half = (max - min) * .5f;
        for (var i = 0; i < sides; i++)
            points[i] = new((points[i].X - centre.X) / half.X * rx, (points[i].Y - centre.Y) / half.Y * rz);
        return points;
    }

    /// <summary>Adds a face of a convex mesh, wound to face away from the mesh's centre.</summary>
    private static void AddOutward(CsgEditableMesh mesh, int[] face)
    {
        var centre = mesh.Vertices.Aggregate(float3.Zero, (sum, v) => sum + v) / mesh.Vertices.Count;
        if (float3.Dot(mesh.FaceNormal(face), mesh.FaceCenter(face) - centre) < 0) Array.Reverse(face);
        mesh.Faces.Add(face);
    }

    /// <summary>Turns a consistently wound closed mesh outward: inside-out meshes have their faces reversed.</summary>
    public static CsgEditableMesh Finish(CsgEditableMesh mesh)
    {
        if (CsgMeshConversion.SignedVolume(mesh) < 0)
            foreach (var face in mesh.Faces) Array.Reverse(face);
        return mesh;
    }

    private static float Finite(float value, float fallback) => float.IsFinite(value) ? value : fallback;
    private static float3 Finite(float3 value, float3 fallback) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) ? value : fallback;
}
