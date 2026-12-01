using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>How a CSG brush combines with the brushes declared before it.</summary>
public enum CsgOperation
{
    Add, Subtract, Intersect
}

/// <summary>
/// Where a CSG brush's tri-planar texture is anchored: <see cref="World"/> lines textures up across neighbouring brushes;
/// <see cref="Object"/> moves, turns and scales the texture with the brush, so a texture laid out for the brush (such as a
/// facade of window bays) stays put wherever it is placed.
/// </summary>
public enum CsgTextureSpace
{
    World, Object
}

/// <summary>
/// The solid shape a CSG brush produces. <see cref="CsgBrush.Size"/> supplies half extents or radii for generated brushes.
/// Paths and profiles can extend outside these dimensions. See <see cref="CsgShapes"/>.
/// </summary>
public enum CsgBrushShape
{
    Box, Sphere, Cylinder, Stairs,
    /// <summary>Editable polygon mesh stored in <see cref="CsgBrush.Mesh"/>; vertices, edges and faces are edited in the scene view.</summary>
    Mesh,
    /// <summary>A ramp: the box with its top sloping up along local +Z.</summary>
    Wedge,
    /// <summary>A cone pointing up local +Y with <see cref="CsgBrush.Sides"/> sides (4 makes a pyramid).</summary>
    Cone,
    /// <summary>A curved band <see cref="CsgBrush.Thickness"/> thick sweeping <see cref="CsgBrush.Angle"/> degrees over the box.</summary>
    Arch,
    /// <summary>A tube with walls <see cref="CsgBrush.Thickness"/> thick.</summary>
    Pipe,
    /// <summary>A shaft between a wider base and capital (<see cref="CsgBrush.BaseHeight"/>, <see cref="CsgBrush.CapitalHeight"/>); 4 sides make it square.</summary>
    Pillar,
    /// <summary>A gable, hip or shed roof (<see cref="CsgBrush.RoofStyle"/>) from the eaves at the bottom of the box to the ridge at its top.</summary>
    Roof,
    /// <summary>Stairs winding <see cref="CsgBrush.Angle"/> degrees around local +Y, from <see cref="CsgBrush.InnerRadius"/> out to the size.</summary>
    CurvedStairs,
    /// <summary>An open or closed sweep of a molding profile along a path.</summary>
    Trim,
    /// <summary>Walls swept around an editable closed footprint.</summary>
    FloorPlan
}

/// <summary>The shape of a <see cref="CsgBrushShape.Roof"/> brush.</summary>
public enum CsgRoofStyle
{
    /// <summary>Two slopes meeting at a ridge along local X, with vertical gable ends.</summary>
    Gable,
    /// <summary>Slopes on all four sides; a square footprint makes a pyramid.</summary>
    Hip,
    /// <summary>One slope rising along local +Z (a lean-to).</summary>
    Shed
}

/// <summary>
/// An editable CSG brush. Several brushes on one entity combine in declaration order:
/// the first seeds the solid, then each following brush applies its operation.
/// The boolean runs at bake time in the editor and at load time in the player.
/// </summary>
public sealed class CsgBrush : ComponentDocument
{
    [JsonSerialization(Name = "shape")]
    public CsgBrushShape Shape = CsgBrushShape.Box;
    [JsonSerialization(Name = "operation")]
    public CsgOperation Operation = CsgOperation.Add;
    /// <summary>Brush center in entity-local coordinates, independent of the entity transform.</summary>
    [JsonSerialization(Name = "center")]
    public float3 Center = float3.Zero;
    /// <summary>Box: half extents (x, y, z). Sphere: x is the radius. Cylinder: x is the radius, y is the half height.</summary>
    [JsonSerialization(Name = "size")]
    public float3 Size = new(1);
    /// <summary>Number of treads for a stair brush. Stairs rise along local +Z.</summary>
    [JsonSerialization(Name = "stepCount")]
    public int StepCount = 8;
    /// <summary>Segments around a cone, pipe or pillar, or along an arch (3-64). 4 makes a square pillar or a pyramid.</summary>
    [JsonSerialization(Name = "sides")]
    public int Sides = 16;
    /// <summary>Wall thickness of an arch band or pipe, and the depth of floating curved-stair steps, in brush units.</summary>
    [JsonSerialization(Name = "thickness")]
    public float Thickness = .25f;
    /// <summary>Degrees an arch sweeps (180 is a half circle) or curved stairs turn.</summary>
    [JsonSerialization(Name = "angle")]
    public float Angle = 180;
    /// <summary>Curved stairs: radius of the steps' inner edge, in brush units; the outer edge is the size.</summary>
    [JsonSerialization(Name = "innerRadius")]
    public float InnerRadius = .5f;
    /// <summary>Curved stairs turn clockwise seen from above as they climb.</summary>
    [JsonSerialization(Name = "clockwise")]
    public bool Clockwise = false;
    /// <summary>Curved stairs fill down to the bottom (up to 350 degrees). Off builds floating steps <see cref="Thickness"/>
    /// deep, which can wind past a full turn.</summary>
    [JsonSerialization(Name = "filled")]
    public bool Filled = true;
    [JsonSerialization(Name = "roofStyle")]
    public CsgRoofStyle RoofStyle = CsgRoofStyle.Gable;
    /// <summary>Pillar: height of the base, in brush units.</summary>
    [JsonSerialization(Name = "baseHeight")]
    public float BaseHeight = .25f;
    /// <summary>Pillar: height of the capital, in brush units.</summary>
    [JsonSerialization(Name = "capitalHeight")]
    public float CapitalHeight = .25f;
    /// <summary>Pillar: the shaft's width as a fraction of the base and capital (0.1-1).</summary>
    [JsonSerialization(Name = "shaftScale")]
    public float ShaftScale = .7f;
    /// <summary>Normalized local points defining trim or floor plan paths.</summary>
    [JsonSerialization(Name = "generatorPath")]
    public float3[] GeneratorPath = [];
    /// <summary>Normalized profile points for trim, pillar rings, or a roof cross-section from eave to eave.</summary>
    [JsonSerialization(Name = "generatorProfile")]
    public float3[] GeneratorProfile = [];
    /// <summary>Closes a trim path into a loop.</summary>
    [JsonSerialization(Name = "closedPath")]
    public bool ClosedPath = false;
    /// <summary>Sideways offset of the stair center at mid-run, as a fraction of the half run.</summary>
    [JsonSerialization(Name = "stairBend")]
    public float StairBend = 0;
    /// <summary>Position and size of an optional perpendicular roof wing, in normalized ridge/span coordinates.</summary>
    [JsonSerialization(Name = "roofWing")]
    public float3 RoofWing = default;
    /// <summary>Editable mesh data for <see cref="CsgBrushShape.Mesh"/>, relative to <see cref="Center"/>. See <see cref="CsgEditableMesh.Encode"/>.</summary>
    [JsonSerialization(Name = "mesh")]
    public string Mesh = "";
    [JsonSerialization(Name = "material")]
    public Material? Material = null;
    /// <summary>Extra materials for individual faces of a <see cref="CsgBrushShape.Mesh"/> brush. A face with slot n
    /// (see <see cref="CsgEditableMesh.FaceMaterials"/>) uses entry n - 1; slot 0 and missing entries use <see cref="Material"/>.</summary>
    [JsonSerialization(Name = "faceMaterials")]
    public Material?[] FaceMaterials = [];

    /// <summary>Material ID of faces in <see cref="CsgEditableMesh.HiddenSlot"/>: solid, collides, never drawn.</summary>
    public const string HiddenMaterial = "csg:hidden";

    /// <summary>Material ID for a face material slot.</summary>
    public string MaterialId(int slot) => slot < 0 ? HiddenMaterial : slot > 0 && slot <= FaceMaterials.Length && FaceMaterials[slot - 1] is { } material
        ? material.Id : Material?.Id ?? "";
    /// <summary>World units covered by one texture repeat on this brush's faces (tri-planar mapping).</summary>
    [JsonSerialization(Name = "textureScale")]
    public float TextureScale = 1;
    /// <summary>World: the texture is fixed in the world. Object: it follows the brush (its centre is a texture corner).</summary>
    [JsonSerialization(Name = "textureSpace")]
    public CsgTextureSpace TextureSpace = CsgTextureSpace.World;
    [JsonSerialization(Name = "collider")]
    public bool Collider = true;
    /// <summary>Physics layer of this brush's real geometry. With <see cref="SlopeCollider"/> on, Default means StairSteps.</summary>
    [JsonSerialization(Name = "layer")]
    public int Layer = PhysicsLayerSettings.Default;
    /// <summary>Adds a second, invisible collider: a smooth slope over the brush that characters walk instead of the steps.</summary>
    [JsonSerialization(Name = "slopeCollider")]
    public bool SlopeCollider = false;
    /// <summary>Physics layer of the smooth slope collider.</summary>
    [JsonSerialization(Name = "slopeLayer")]
    public int SlopeLayer = PhysicsLayerSettings.StairSlope;
    /// <summary>
    /// How far the smooth slope reaches past the stairs at both ends: a flat landing at the top height and the slope
    /// continued down under the ground at the bottom. Stairs then meet a floor that is a little short of them or a little
    /// lower without a gap or a lip.
    /// </summary>
    [JsonSerialization(Name = "slopeExtension")]
    public float SlopeExtension = .3f;
    /// <summary>Layer the real geometry collides on. A slope brush left on Default moves its steps to StairSteps.</summary>
    public int GeometryLayer => SlopeCollider && Layer == PhysicsLayerSettings.Default ? PhysicsLayerSettings.StairSteps : PhysicsLayerSettings.Clamp(Layer);

    /// <summary>
    /// The smooth slope in world space, or none when <see cref="SlopeCollider"/> is off or the brush does not rise.
    /// Curved stairs follow the tread cross sections with joined ramp segments.
    /// A wedge from the bottom front edge of the first step up to the top back edge of the last step, across the full width,
    /// reaching <see cref="SlopeExtension"/> further at both ends (a flat landing at the top, the slope continued under
    /// the ground at the bottom). The rise direction comes from a plane fitted to the treads, so any brush orientation and
    /// mesh stairs work.
    /// </summary>
    public CollisionHull[] SlopeHulls(float4x4 world)
    {
        if (!SlopeCollider)
            return [];
        if (Shape is CsgBrushShape.Stairs or CsgBrushShape.CurvedStairs)
            return CsgStairPath.Slope(this, world);
        var solid = Solid(world);
        var points = solid.Polygons.SelectMany(polygon => polygon.Vertices).ToArray();
        if (points.Length < 4)
            return [];
        // Least-squares plane y = a*x + b*z + c through the upward-facing tread vertices; (a, b) points uphill.
        var treads = solid.Polygons.Where(polygon => polygon.Vertices.Length >= 3
            && float3.Normalize(float3.Cross(polygon.Vertices[1] - polygon.Vertices[0], polygon.Vertices[2] - polygon.Vertices[0])).Y > .5f)
            .SelectMany(polygon => polygon.Vertices).ToArray();
        if (treads.Length < 3)
            return [];
        var mean = treads.Aggregate(float3.Zero, (sum, point) => sum + point) / treads.Length;
        double xx = 0, xz = 0, zz = 0, xy = 0, zy = 0;
        foreach (var point in treads)
        {
            double dx = point.X - mean.X, dy = point.Y - mean.Y, dz = point.Z - mean.Z;
            xx += dx * dx; xz += dx * dz; zz += dz * dz; xy += dx * dy; zy += dz * dy;
        }
        var determinant = xx * zz - xz * xz;
        if (Math.Abs(determinant) < 1e-9)
            return [];
        var uphill = new float2((float)((xy * zz - zy * xz) / determinant), (float)((zy * xx - xy * xz) / determinant));
        if (uphill.LengthSquared() < 1e-6f)
            return [];
        uphill = float2.Normalize(uphill);
        var across = new float2(-uphill.Y, uphill.X);
        float runMin = float.MaxValue, runMax = float.MinValue, sideMin = float.MaxValue, sideMax = float.MinValue, low = float.MaxValue, high = float.MinValue;
        foreach (var point in points)
        {
            var flat = new float2(point.X, point.Z);
            var run = float2.Dot(flat, uphill);
            var side = float2.Dot(flat, across);
            runMin = Math.Min(runMin, run); runMax = Math.Max(runMax, run);
            sideMin = Math.Min(sideMin, side); sideMax = Math.Max(sideMax, side);
            low = Math.Min(low, point.Y); high = Math.Max(high, point.Y);
        }
        float3 At(float run, float side, float y)
        {
            var flat = uphill * run + across * side;
            return new(flat.X, y, flat.Y);
        }
        // Bottom front edge (the slope continued down under the ground), top back edge, the landing's far edge, and the
        // bottom under it, each across the full width. A convex profile: one hull.
        var extension = float.IsFinite(SlopeExtension) ? Math.Max(0, SlopeExtension) : 0;
        var below = runMax - runMin > 1e-4f ? extension * (high - low) / (runMax - runMin) : 0;
        var foot = low - below;
        float3[] wedge =
        [
            At(runMin - extension, sideMin, foot), At(runMin - extension, sideMax, foot),
            At(runMax, sideMin, high), At(runMax, sideMax, high),
            At(runMax + extension, sideMin, high), At(runMax + extension, sideMax, high),
            At(runMax + extension, sideMin, foot), At(runMax + extension, sideMax, foot)
        ];
        return CollisionHulls.Convex(wedge) is { } hull ? [hull] : [];
    }

    /// <summary>Builds this brush's solid in world space.</summary>
    /// <param name="surfaceOwner">When positive, faces carry <see cref="CsgPolygon.SurfaceTag"/> of this owner and their material slot.</param>
    public CsgSolid Solid(float4x4 world, int surfaceOwner = 0)
    {
        var local = Shape switch
        {
            CsgBrushShape.Sphere => CsgBrushes.Sphere(new float3(0), Size.X),
            CsgBrushShape.Cylinder => CsgBrushes.Cylinder(new float3(0, -Size.Y, 0), new float3(0, Size.Y, 0), Size.X),
            CsgBrushShape.Box => CsgBrushes.Box(new float3(0), Size),
            // Mesh brushes and generated shapes (CsgShapes) build from their editable mesh.
            _ => null
        };
        var matrix = float4x4.CreateTranslation(Center) * world;
        if (local == null)
            return EditableMesh().ToSolid(matrix, surfaceOwner);
        var solid = local.Transform(matrix);
        foreach (var polygon in solid.Polygons)
            polygon.Surface = CsgPolygon.SurfaceTag(surfaceOwner, 0);
        return solid;
    }

    /// <summary>
    /// The brush as an editable mesh relative to <see cref="Center"/>. Mesh brushes parse their stored data;
    /// primitives (and mesh brushes with missing data) generate clean topology from their size.
    /// </summary>
    public CsgEditableMesh EditableMesh() => Shape switch
    {
        CsgBrushShape.Mesh => CsgEditableMesh.Parse(Mesh) ?? CsgEditableMesh.FromShape(CsgBrushShape.Box, Size),
        CsgBrushShape.Box or CsgBrushShape.Sphere or CsgBrushShape.Cylinder => CsgEditableMesh.FromShape(Shape, Size, StepCount),
        _ => CsgShapes.Build(this)
    };

    /// <summary>Combines brushes in declaration order into one solid, or null when there are none.</summary>
    /// <param name="surfaceOwners">Optional per-brush owner IDs (1-based, 0 = untagged). Result polygons then carry
    /// <see cref="CsgPolygon.SurfaceTag"/> of the brush face they came from, so materials never need guessing from position.</param>
    public static CsgSolid? Combine(IEnumerable<(CsgBrush Brush, float4x4 World)> brushes, IReadOnlyList<int>? surfaceOwners = null)
    {
        var list = brushes.ToList();
        int Owner(int index) => surfaceOwners != null && index < surfaceOwners.Count ? surfaceOwners[index] : 0;
        if (CsgManifold.Available)
        {
            // Stairs go in as their extruded editable mesh; the managed BSP is only a fallback (it is slow and recursive,
            // so a large group sent to it overflows the stack).
            var native = CsgManifold.Combine(list.Select((brush, index) => (brush.Brush.Shape, brush.Brush.Size, float4x4.CreateTranslation(brush.Brush.Center) * brush.World, brush.Brush.Operation,
                brush.Brush.Shape is CsgBrushShape.Box or CsgBrushShape.Sphere or CsgBrushShape.Cylinder ? null : brush.Brush.EditableMesh(), Owner(index))));
            if (native != null)
                return native;
        }
        CsgSolid? result = null;
        for (var index = 0; index < list.Count; index++)
        {
            var (brush, world) = list[index];
            var solid = brush.Solid(world, Owner(index));
            if (result == null)
            {
                result = solid;
                continue;
            }
            result = brush.Operation switch
            {
                CsgOperation.Subtract => result.Subtract(solid),
                CsgOperation.Intersect => result.Intersect(solid),
                _ => result.Union(solid)
            };
        }
        return result;
    }
}
