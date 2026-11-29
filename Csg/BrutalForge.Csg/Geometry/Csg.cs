using Brutal.Numerics;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// A convex planar polygon on the surface of a CSG solid. Vertices are stored in
/// counter-clockwise order viewed from the outward side, so the plane normal is
/// the outward face normal.
/// </summary>
public sealed class CsgPolygon
{
    public float3[] Vertices;
    public float3 PlaneNormal;
    public float PlaneD;
    /// <summary>Surface tag propagated through splits, used to assign materials after baking. 0 means untagged.</summary>
    public int Surface;

    /// <summary>Surface tag for face material <paramref name="slot"/> of source <paramref name="owner"/> (1-based).</summary>
    public static int SurfaceTag(int owner, int slot) => owner <= 0 ? 0 : owner * 1024 + Math.Clamp(slot, -1, 1021) + 2;

    /// <summary>Splits a tag from <see cref="SurfaceTag"/>; false for untagged polygons.</summary>
    public static bool TryReadSurface(int surface, out int owner, out int slot)
    {
        owner = surface / 1024;
        slot = surface % 1024 - 2;
        return surface > 0 && owner > 0;
    }

    public CsgPolygon(float3[] vertices)
    {
        Vertices = vertices;
        (PlaneNormal, PlaneD) = PlaneFromPoints(vertices);
    }

    internal CsgPolygon(float3[] vertices, float3 normal, float d)
    {
        Vertices = vertices;
        PlaneNormal = normal;
        PlaneD = d;
    }

    public CsgPolygon Clone() => new((float3[])Vertices.Clone(), PlaneNormal, PlaneD) { Surface = Surface };

    public void Flip()
    {
        Array.Reverse(Vertices);
        PlaneNormal = -PlaneNormal;
        PlaneD = -PlaneD;
    }

    private static (float3 Normal, float D) PlaneFromPoints(float3[] vertices)
    {
        // Newell's method gives a stable outward normal for convex planar loops.
        float nx = 0, ny = 0, nz = 0;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            nx += (a.Y - b.Y) * (a.Z + b.Z);
            ny += (a.Z - b.Z) * (a.X + b.X);
            nz += (a.X - b.X) * (a.Y + b.Y);
        }
        var normal = new float3(nx, ny, nz);
        var length = normal.LengthSquared();
        if (length < 1e-20f)
            normal = float3.UnitY;
        else
            normal = float3.Normalize(normal);
        return (normal, float3.Dot(normal, vertices[0]));
    }
}

/// <summary>A flat-shaded triangle produced by triangulating a CSG solid.</summary>
public readonly record struct CsgTriangle(float3 A, float3 B, float3 C, float3 Normal);

/// <summary>
/// A closed, watertight solid expressed as a set of polygons, with boolean union,
/// subtraction and intersection implemented on a BSP tree.
/// </summary>
public sealed class CsgSolid
{
    public const float Epsilon = 1e-5f;

    public List<CsgPolygon> Polygons { get; }

    public CsgSolid(List<CsgPolygon> polygons) => Polygons = polygons;

    public CsgSolid Clone() => new(Polygons.Select(polygon => polygon.Clone()).ToList());

    public CsgSolid Union(CsgSolid other) => BspUnion(other);

    public CsgSolid Subtract(CsgSolid other) => BspSubtract(other);

    public CsgSolid Intersect(CsgSolid other) => BspIntersect(other);

    private CsgSolid BspUnion(CsgSolid other)
    {
        var a = new CsgNode(Clone().Polygons);
        var b = new CsgNode(other.Clone().Polygons);
        a.ClipTo(b);
        b.ClipTo(a);
        b.Invert();
        b.ClipTo(a);
        b.Invert();
        a.Build(b.AllPolygons());
        return new CsgSolid(a.AllPolygons());
    }

    private CsgSolid BspSubtract(CsgSolid other)
    {
        var a = new CsgNode(Clone().Polygons);
        var b = new CsgNode(other.Clone().Polygons);
        a.Invert();
        a.ClipTo(b);
        b.ClipTo(a);
        b.Invert();
        b.ClipTo(a);
        b.Invert();
        a.Build(b.AllPolygons());
        a.Invert();
        return new CsgSolid(a.AllPolygons());
    }

    private CsgSolid BspIntersect(CsgSolid other)
    {
        var a = new CsgNode(Clone().Polygons);
        var b = new CsgNode(other.Clone().Polygons);
        a.Invert();
        b.ClipTo(a);
        b.Invert();
        a.ClipTo(b);
        b.ClipTo(a);
        a.Build(b.AllPolygons());
        a.Invert();
        return new CsgSolid(a.AllPolygons());
    }

    public CsgSolid Inverse()
    {
        var result = Clone();
        foreach (var polygon in result.Polygons)
            polygon.Flip();
        return result;
    }

    /// <summary>Transforms every vertex and recomputes face planes. Handles non-uniform scale and reflection.</summary>
    public CsgSolid Transform(float4x4 matrix)
    {
        var polygons = Polygons.Select(polygon =>
        {
            var vertices = polygon.Vertices.Select(vertex => float3.Transform(vertex, matrix)).ToArray();
            return new CsgPolygon(vertices) { Surface = polygon.Surface };
        }).ToList();
        return new CsgSolid(polygons);
    }

    /// <summary>Fan-triangulates each polygon into flat-shaded triangles.</summary>
    public List<CsgTriangle> Triangulate()
    {
        var triangles = new List<CsgTriangle>();
        foreach (var polygon in Polygons)
        {
            if (polygon.Vertices.Length < 3)
                continue;
            for (var i = 1; i < polygon.Vertices.Length - 1; i++)
                triangles.Add(new(polygon.Vertices[0], polygon.Vertices[i], polygon.Vertices[i + 1], polygon.PlaneNormal));
        }
        return triangles;
    }
}

/// <summary>Plane classification and polygon splitting shared by the BSP tree.</summary>
internal static class CsgPlane
{
    internal const int Coplanar = 0;
    internal const int Front = 1;
    internal const int Back = 2;
    internal const int Spanning = 3;

    internal static void SplitPolygon(CsgPolygon polygon, float3 normal, float d,
        List<CsgPolygon> coplanarFront, List<CsgPolygon> coplanarBack,
        List<CsgPolygon> front, List<CsgPolygon> back)
    {
        var vertices = polygon.Vertices;
        var type = 0;
        var types = new int[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var t = float3.Dot(normal, vertices[i]) - d;
            var kind = t < -CsgSolid.Epsilon ? Back : t > CsgSolid.Epsilon ? Front : Coplanar;
            type |= kind;
            types[i] = kind;
        }
        switch (type)
        {
            case Coplanar:
                (float3.Dot(normal, polygon.PlaneNormal) > 0 ? coplanarFront : coplanarBack).Add(polygon);
                break;
            case Front:
                front.Add(polygon);
                break;
            case Back:
                back.Add(polygon);
                break;
            case Spanning:
            {
                var f = new List<float3>();
                var b = new List<float3>();
                for (var i = 0; i < vertices.Length; i++)
                {
                    var j = (i + 1) % vertices.Length;
                    var ti = types[i];
                    var tj = types[j];
                    var vi = vertices[i];
                    var vj = vertices[j];
                    if (ti != Back)
                        f.Add(vi);
                    if (ti != Front)
                        b.Add(vi);
                    if ((ti | tj) == Spanning)
                    {
                        var t = (d - float3.Dot(normal, vi)) / float3.Dot(normal, vj - vi);
                        var v = vi + (vj - vi) * t;
                        f.Add(v);
                        b.Add(v);
                    }
                }
                if (f.Count >= 3)
                    front.Add(new CsgPolygon(f.ToArray(), polygon.PlaneNormal, polygon.PlaneD) { Surface = polygon.Surface });
                if (b.Count >= 3)
                    back.Add(new CsgPolygon(b.ToArray(), polygon.PlaneNormal, polygon.PlaneD) { Surface = polygon.Surface });
                break;
            }
        }
    }
}

/// <summary>A BSP tree node holding coplanar polygons and front/back subtrees.</summary>
internal sealed class CsgNode
{
    private float3 planeNormal;
    private float planeD;
    private bool hasPlane;
    private CsgNode? front;
    private CsgNode? back;
    private readonly List<CsgPolygon> polygons = [];

    public CsgNode()
    {
    }

    public CsgNode(List<CsgPolygon> polygons) => Build(polygons);

    public void Invert()
    {
        for (var i = 0; i < polygons.Count; i++)
            polygons[i].Flip();
        planeNormal = -planeNormal;
        planeD = -planeD;
        (front, back) = (back, front);
        front?.Invert();
        back?.Invert();
    }

    public List<CsgPolygon> ClipPolygons(List<CsgPolygon> list)
    {
        if (!hasPlane)
            return new List<CsgPolygon>(list);
        var frontList = new List<CsgPolygon>();
        var backList = new List<CsgPolygon>();
        foreach (var polygon in list)
            CsgPlane.SplitPolygon(polygon, planeNormal, planeD, frontList, backList, frontList, backList);
        if (front != null)
            frontList = front.ClipPolygons(frontList);
        if (back != null)
            backList = back.ClipPolygons(backList);
        else
            backList = [];
        frontList.AddRange(backList);
        return frontList;
    }

    public void ClipTo(CsgNode bsp)
    {
        var clipped = bsp.ClipPolygons(polygons);
        polygons.Clear();
        polygons.AddRange(clipped);
        front?.ClipTo(bsp);
        back?.ClipTo(bsp);
    }

    public List<CsgPolygon> AllPolygons()
    {
        var result = new List<CsgPolygon>(polygons);
        if (front != null)
            result.AddRange(front.AllPolygons());
        if (back != null)
            result.AddRange(back.AllPolygons());
        return result;
    }

    public void Build(List<CsgPolygon> list)
    {
        if (list.Count == 0)
            return;
        if (!hasPlane)
        {
            hasPlane = true;
            planeNormal = list[0].PlaneNormal;
            planeD = list[0].PlaneD;
        }
        var frontList = new List<CsgPolygon>();
        var backList = new List<CsgPolygon>();
        foreach (var polygon in list)
            CsgPlane.SplitPolygon(polygon, planeNormal, planeD, polygons, polygons, frontList, backList);
        if (frontList.Count > 0)
        {
            front ??= new CsgNode();
            front.Build(frontList);
        }
        if (backList.Count > 0)
        {
            back ??= new CsgNode();
            back.Build(backList);
        }
    }
}
