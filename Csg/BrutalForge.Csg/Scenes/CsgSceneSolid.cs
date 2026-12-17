using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using Brutal.Numerics;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Shared boolean result for primitive scene rendering and gameplay collision.</summary>
public static class CsgSceneSolid
{
    /// <summary>One material's share of the boolean result. <see cref="TextureScale"/> is world units per texture repeat.</summary>
    public sealed record Part(string MaterialId, bool Collider, CsgSolid Solid, float TextureScale = 1, int Layer = 0)
    {
        /// <summary>World-to-texture-space transform for the tri-planar mapping (identity for world-space textures).</summary>
        public float4x4 TextureFrame { get; init; } = float4x4.Identity;
        /// <summary>False for faces painted <see cref="CsgBrush.HiddenMaterial"/>: they collide but are not drawn.</summary>
        public bool Visible => MaterialId != CsgBrush.HiddenMaterial;
    }
    private sealed class Cache
    {
        public string? Signature;
        public BrushSnapshot[]? Brushes;
        public Part[] Parts = [];
        public CsgSolid? Solid;
    }
    // Moving unrelated actors must not serialize the entire level every frame. Watch brush
    // documents for edits and still compare placement, ancestor activity and hierarchy order.
    private sealed class Revision
    {
        public long Value;
        public Revision(AssetNode component) => component.Changed += (_, _) => Value++;
    }
    private static readonly ConditionalWeakTable<AssetNode, Revision> revisions = new();
    private sealed class BrushSnapshot(AssetNode component)
    {
        private readonly AssetNode brush = component;
        private readonly long revision = RevisionOf(component);
        private readonly float4x4 world = BrushWorld(component.Parent!);
        private readonly (string? Id, string? Active)[] hierarchy = component.Ancestors("entity").Select(State).ToArray();
        private static (string?, string?) State(AssetNode node) => ((string?)node.Property("id"), (string?)node.Property("active"));
        private static long RevisionOf(AssetNode node) => revisions.GetValue(node, static c => new Revision(c)).Value;
        public bool Matches(AssetNode node)
        {
            if (node != brush || revision != RevisionOf(node) || world != BrushWorld(node.Parent!)) return false;
            var index = 0;
            for (var parent = node.Parent; parent != null; parent = parent.Parent)
                if (parent.Name == "entity" && (index == hierarchy.Length || hierarchy[index++] != State(parent)))
                    return false;
            return index == hierarchy.Length;
        }
    }
    private static readonly ConditionalWeakTable<AssetNode, Cache> caches = new();
    internal static void TransferCache(AssetNode source, AssetNode target)
    {
        if (caches.TryGetValue(source, out var cache))
            caches.Add(target, cache);
    }
    public static void ClearCache(AssetNode root)
    {
        if (caches.TryGetValue(root, out var cache))
            cache.Signature = null;
    }
    public static bool HasCsgBrush(AssetNode entity)
    {
        return entity.Children("component").Any(c => (string?)c.Property("type") == "Engine.CsgBrush");
    }
    /// <summary>True when the entity or any descendant owns a CSG brush, so moving it changes the boolean result.</summary>
    public static bool AffectsCsg(AssetNode entity) => entity.DescendantsAndSelf("entity").Any(HasCsgBrush);
    /// <summary>
    /// Brush placement in render space. Imported (non-native) level and prefab entities keep converted-handedness
    /// transforms that render and draw gizmos mirrored on Z, so their brushes must use the same mirrored matrix.
    /// </summary>
    public static float4x4 BrushWorld(AssetNode entity)
    {
        var world = SceneDocument.World(entity);
        var transform = entity.Child("transform");
        if ((bool?)transform?.Property("native") == true)
            return world;
        var root = entity.Ancestors().LastOrDefault() ?? entity;
        if (root.Name != "level" && !(root.Name == "prefab" && transform?.Property("world") != null))
            return world;
        var reflect = float4x4.CreateScale(1, 1, -1);
        return reflect * world * reflect;
    }
    public static CsgSolid? Get(SceneDocument scene)
    {
        GetParts(scene);
        return caches.GetOrCreateValue(scene.Root).Solid;
    }
    public static Part[] GetParts(SceneDocument scene)
    {
        var cache = caches.GetOrCreateValue(scene.Root);
        var brushes = scene.Entities.SelectMany(e => e.Children("component"))
            .Where(c => (string?)c.Property("type") == "Engine.CsgBrush");
        if (cache.Signature != null && cache.Brushes is { } previous && Unchanged(brushes, previous))
            return cache.Parts;
        var current = brushes.ToArray();
        var signature = string.Join("|", current.Select(c => c.ToJson() + BrushWorld(c.Parent!).ToString()
            + string.Join(",", c.Ancestors("entity").Select(a => (string?)a.Property("id") + ":" + (string?)a.Property("active")))));
        if (signature != cache.Signature)
        {
            cache.Parts = Evaluate(scene.Root, scene.Materials?.Catalog);
            cache.Solid = cache.Parts.Length == 0 ? null : new CsgSolid(cache.Parts.SelectMany(p => p.Solid.Polygons).ToList());
            cache.Signature = signature;
        }
        cache.Brushes = current.Select(c => new BrushSnapshot(c)).ToArray();
        return cache.Parts;
    }
    private static bool Unchanged(IEnumerable<AssetNode> brushes, BrushSnapshot[] previous)
    {
        var index = 0;
        foreach (var brush in brushes)
            if (index == previous.Length || !previous[index++].Matches(brush)) return false;
        return index == previous.Length;
    }
    /// <summary>
    /// A material the game no longer has (or never shipped, e.g. picked from the full source catalog for a Workshop level)
    /// falls back to the default material with a warning, as in the editor, instead of failing the whole level.
    /// </summary>
    public static CsgBrush LoadBrush(AssetNode component, GameAssetCatalog? catalog, bool warnMissing = false)
    {
        var brush = (CsgBrush)ComponentDocument.Load(typeof(CsgBrush), component, catalog, null, allowMissingAssetReferences: true);
        if (warnMissing && catalog != null)
            foreach (var reference in component.DescendantsAndSelf()
                         .Where(node => (string?)(node.Property("assetType") ?? node.Parent?.Property("assetType")) == "Engine.Material")
                         .Select(node => (string?)node.Property("ref")).Where(id => !string.IsNullOrEmpty(id) && !catalog.Assets.ContainsKey(id)).Distinct())
                Log.Warning($"CSG brush material {reference} is missing; using the default material.");
        return brush;
    }
    private static readonly Brutal.Logging.LogCategory Log = Brutal.Logging.LogCategory.Make("CSG");
    /// <summary>Additive brushes retain their material; subtract/intersect modifiers affect every material solid after all additive brushes.</summary>
    /// <remarks>Subtractive brushes never cut additive brushes in their own descendant hierarchy.</remarks>
    public static Part[] Evaluate(AssetNode root, GameAssetCatalog? catalog = null)
    {
        var brushes = root.Descendants("entity")
            .Where(e => e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false))
            .SelectMany(e => e.Children("component")
                .Where(c => (string?)c.Property("type") == "Engine.CsgBrush" && (bool?)c.Property("enabled") != false)
                .Select(c => (Entity: e, Brush: LoadBrush(c, catalog, warnMissing: true), World: BrushWorld(e))))
            // Owner is the brush's 1-based position: result polygons are tagged with it (see CsgPolygon.SurfaceTag).
            .Select((b, index) => (b.Entity, b.Brush, b.World, Owner: index + 1)).ToArray();
        var parts = new List<Part>();
        // Additions combine per material and per collision layer, so each part keeps one physics layer.
        foreach (var (material, layer) in brushes.Where(b => b.Brush.Operation == CsgOperation.Add).Select(b => (b.Brush.Material?.Id ?? "", b.Brush.GeometryLayer)).Distinct())
        {
            var additions = brushes.Where(b => b.Brush.Operation == CsgOperation.Add && (b.Brush.Material?.Id ?? "") == material && b.Brush.GeometryLayer == layer).ToArray();
            var modifiers = brushes.Where(b => b.Brush.Operation != CsgOperation.Add).ToArray();
            // Group additions by applicable modifiers so the common case still uses one native boolean pass.
            var groups = additions.GroupBy(add => string.Join(",", modifiers.Select((modifier, index) => (modifier, index))
                .Where(m => m.modifier.Brush.Operation != CsgOperation.Subtract
                    || !add.Entity.AncestorsAndSelf("entity").Skip(1).Contains(m.modifier.Entity))
                .Select(m => m.index)));
            CsgSolid? combined = null;
            foreach (var group in groups)
            {
                var applicable = group.Key.Length == 0 ? [] : group.Key.Split(',').Select(index => modifiers[int.Parse(index)]).ToArray();
                var selected = group.Concat(applicable).ToArray();
                if (CsgBrush.Combine(selected.Select(b => (b.Brush, b.World)), selected.Select(b => b.Owner).ToArray()) is { } solid)
                {
                    combined = combined == null ? solid : combined.Union(solid);
                }
            }
            if (combined != null)
                parts.AddRange(SplitFaceMaterials(material, additions.Any(b => b.Brush.Collider), combined, additions.Select(b => (b.Brush, b.World, b.Owner)))
                    .Select(part => part with { Layer = layer }));
        }
        return parts.ToArray();
    }

    /// <summary>Smooth slope colliders of every active brush with <see cref="CsgBrush.SlopeCollider"/> on, in world space.</summary>
    public static (int Layer, CollisionHull[] Hulls)[] Slopes(AssetNode root, GameAssetCatalog? catalog = null)
        => root.Descendants("entity")
            .Where(e => e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false))
            .SelectMany(e => e.Children("component")
                .Where(c => (string?)c.Property("type") == "Engine.CsgBrush" && (bool?)c.Property("enabled") != false)
                .Select(c => (Brush: LoadBrush(c, catalog), World: BrushWorld(e))))
            .Where(b => b.Brush.SlopeCollider && b.Brush.Operation == CsgOperation.Add)
            .Select(b => (PhysicsLayerSettings.Clamp(b.Brush.SlopeLayer), b.Brush.SlopeHulls(b.World)))
            .ToArray();

    private readonly record struct PaintedFace(float3 Min, float3 Max, float3 Normal, float Distance, float3[] Loop, string Material, float Scale,
        int Owner, (float3 A, float3 B, float3 C)[] Triangles, int Frame = 0);

    /// <summary>
    /// Splits a material group's result by the brush face each polygon lies on: its face material
    /// (see <see cref="CsgBrush.FaceMaterials"/>) and its brush's <see cref="CsgBrush.TextureScale"/>.
    /// Faces created by subtract/intersect modifiers keep the group material and its most common scale.
    /// The boolean may simplify away the vertices along a border between coplanar faces of one brush, returning
    /// triangles that span both; those are clipped back against the brush's own faces (see <see cref="SplitAcrossFaces"/>)
    /// using the source tag the boolean carries (<see cref="CsgPolygon.Surface"/>).
    /// </summary>
    private static IEnumerable<Part> SplitFaceMaterials(string material, bool collider, CsgSolid solid, IEnumerable<(CsgBrush Brush, float4x4 World, int Owner)> brushes)
    {
        const float tolerance = 1e-3f;
        var list = brushes.ToList();
        var scales = list.GroupBy(b => Scale(b.Brush)).OrderByDescending(g => g.Count()).ToList();
        var fallbackScale = scales.Count == 0 ? 1 : scales[0].Key;
        if (scales.Count <= 1 && list.All(b => b.Brush.TextureSpace == CsgTextureSpace.World && (b.Brush.Shape != CsgBrushShape.Mesh || !b.Brush.EditableMesh().HasFaceMaterials)))
        {
            yield return new(material, collider, solid, fallbackScale);
            yield break;
        }
        var owners = list.ToDictionary(b => b.Owner, b => b.Brush);
        var faces = new List<PaintedFace>();
        // Texture frames: 0 is world space; object-space brushes add their own world-to-brush transform.
        var frames = new List<float4x4> { float4x4.Identity };
        var ownerFrames = new Dictionary<int, int>();
        foreach (var (brush, world, owner) in list)
        {
            var mesh = brush.EditableMesh();
            var matrix = float4x4.CreateTranslation(brush.Center) * world;
            var frame = 0;
            if (brush.TextureSpace == CsgTextureSpace.Object && float4x4.Invert(matrix, out var toBrush))
            {
                frame = frames.Count;
                frames.Add(toBrush);
            }
            ownerFrames[owner] = frame;
            var mirrored = matrix.GetDeterminant() < 0;
            var points = mesh.Vertices.Select(vertex => float3.Transform(vertex, matrix)).ToArray();
            var painted = brush.Shape == CsgBrushShape.Mesh && mesh.HasFaceMaterials;
            for (var f = 0; f < mesh.Faces.Count; f++)
            {
                var id = brush.Shape == CsgBrushShape.Mesh ? brush.MaterialId(mesh.FaceMaterial(f)) : material;
                var loop = mesh.Faces[f].Select(index => points[index]).ToArray();
                if (mirrored) Array.Reverse(loop);
                var normal = Newell(loop);
                if (normal.LengthSquared() < 1e-12f) continue;
                normal = float3.Normalize(normal);
                float3 min = loop[0], max = loop[0];
                foreach (var point in loop) { min = float3.Min(min, point); max = float3.Max(max, point); }
                var center = loop.Aggregate(float3.Zero, (sum, point) => sum + point) / loop.Length;
                // Triangles are only needed to clip polygons on painted brushes.
                var triangles = painted ? mesh.Triangulate(f).Select(t => (points[t.Item1], points[t.Item2], points[t.Item3])).ToArray() : [];
                faces.Add(new(min - new float3(tolerance), max + new float3(tolerance), normal, float3.Dot(normal, center), loop, id, Scale(brush), owner, triangles, frame));
            }
        }
        // Each polygon takes a face that contains its centre, else the group values; spheres and cylinders, tessellated
        // differently by the boolean, always fall back. Where faces of several brushes cover the same spot in one plane
        // (the boolean keeps only one brush's triangles there) a visible face beats one painted hidden, and the polygon's
        // own brush beats the others. Polygons that straddle a border between differently painted faces of their own
        // brush are first cut along it, using the boolean's source tag.
        // Only brushes painted with several materials can return polygons that straddle a material border.
        var paintedFaces = faces.GroupBy(face => face.Owner).Where(group => group.Select(face => face.Material).Distinct().Count() > 1)
            .ToDictionary(group => group.Key, group => group.ToList());
        var split = new Dictionary<(string, float, int), List<CsgPolygon>>();
        foreach (var polygon in solid.Polygons)
        {
            List<(string Material, CsgPolygon Piece)>? pieces = null;
            var pieceScale = fallbackScale;
            var pieceFrame = 0;
            if (!CsgPolygon.TryReadSurface(polygon.Surface, out var owner, out _)) owner = 0;
            if (owner > 0 && paintedFaces.TryGetValue(owner, out var ownerFaces)
                && owners.TryGetValue(owner, out var source) && source.Shape == CsgBrushShape.Mesh)
            {
                pieces = SplitAcrossFaces(polygon, owner, ownerFaces, tolerance);
                pieceScale = Scale(source);
                pieceFrame = ownerFrames.GetValueOrDefault(owner);
            }
            if (pieces == null)
                Add(polygon, Lookup(polygon, owner) ?? (material, fallbackScale, 0));
            else
                foreach (var (pieceMaterial, piece) in pieces)
                    Add(piece, Lookup(piece, owner) ?? (pieceMaterial, pieceScale, pieceFrame));
        }
        void Add(CsgPolygon polygon, (string, float, int) target)
        {
            if (!split.TryGetValue(target, out var polygons)) split[target] = polygons = [];
            polygons.Add(polygon);
        }
        (string, float, int)? Lookup(CsgPolygon polygon, int owner)
        {
            var normal = Newell(polygon.Vertices);
            if (normal.LengthSquared() <= 1e-12f) return null;
            normal = float3.Normalize(normal);
            var center = polygon.Vertices.Aggregate(float3.Zero, (sum, point) => sum + point) / polygon.Vertices.Length;
            PaintedFace? visible = null, hidden = null;
            foreach (var face in faces)
            {
                if (center.X < face.Min.X || center.Y < face.Min.Y || center.Z < face.Min.Z
                    || center.X > face.Max.X || center.Y > face.Max.Y || center.Z > face.Max.Z) continue;
                if (float3.Dot(normal, face.Normal) < .999f || MathF.Abs(float3.Dot(face.Normal, center) - face.Distance) > tolerance) continue;
                if (!InsideLoop(face.Loop, face.Normal, center)) continue;
                if (face.Material == CsgBrush.HiddenMaterial) { hidden ??= face; continue; }
                if (face.Owner == owner) return (face.Material, face.Scale, face.Frame);
                visible ??= face;
            }
            var chosen = visible ?? hidden;
            return chosen is { } found ? (found.Material, found.Scale, found.Frame) : null;
        }
        foreach (var ((id, scale, frame), polygons) in split)
            yield return new(id, collider, new CsgSolid(polygons), scale) { TextureFrame = frames[frame] };

        static float Scale(CsgBrush brush) => brush.TextureScale > 1e-4f && float.IsFinite(brush.TextureScale) ? brush.TextureScale : 1;
    }

    /// <summary>
    /// Clips a result polygon against its owner's coplanar source faces when those faces carry different materials,
    /// so each piece takes the material of the face it lies on. Null when no split is needed or the faces do not cover it.
    /// </summary>
    private static List<(string Material, CsgPolygon Piece)>? SplitAcrossFaces(CsgPolygon polygon, int owner, List<PaintedFace> faces, float tolerance)
    {
        var polygonNormal = Newell(polygon.Vertices);
        if (polygonNormal.LengthSquared() < 1e-12f) return null;
        polygonNormal = float3.Normalize(polygonNormal);
        // Test the vertices against each face's own plane: a thin result triangle's normal is too imprecise to compare
        // plane distances far from the origin (6e-5 of normal error is 1.6 cm at 250 m).
        var coplanar = faces.Where(face => face.Owner == owner && float3.Dot(polygonNormal, face.Normal) > .999f
            && polygon.Vertices.All(v => MathF.Abs(float3.Dot(face.Normal, v) - face.Distance) <= tolerance * 5)).ToList();
        if (coplanar.Select(face => face.Material).Distinct().Count() < 2) return null;
        var normal = coplanar[0].Normal;
        var area = Area(polygon.Vertices, normal);
        var covered = 0f;
        var pieces = new List<(string, CsgPolygon)>();
        foreach (var face in coplanar)
        foreach (var (a, b, c) in face.Triangles)
        {
            var piece = Clip(polygon.Vertices, [a, b, c], normal);
            var pieceArea = piece.Length < 3 ? 0 : Area(piece, normal);
            if (pieceArea <= area * 1e-5f) continue;
            covered += pieceArea;
            pieces.Add((face.Material, new CsgPolygon(piece, polygon.PlaneNormal, polygon.PlaneD) { Surface = polygon.Surface }));
        }
        // Gaps mean the result is not covered by these faces (e.g. cut by a modifier); keep the whole polygon then.
        // A polygon wholly inside one face also takes that face's material: the boolean can carry a neighbour's tag onto it.
        return pieces.Count > 0 && MathF.Abs(covered - area) <= area * .02f ? pieces : null;
    }

    /// <summary>Clips a convex polygon by a triangle in its plane (Sutherland-Hodgman over the triangle's three edges).</summary>
    private static float3[] Clip(float3[] polygon, float3[] triangle, float3 normal)
    {
        var output = polygon.ToList();
        for (var edge = 0; edge < 3 && output.Count > 0; edge++)
        {
            var a = triangle[edge];
            var b = triangle[(edge + 1) % 3];
            var opposite = triangle[(edge + 2) % 3];
            var inward = MathF.Sign(float3.Dot(float3.Cross(b - a, opposite - a), normal));
            if (inward == 0) return [];
            float Side(float3 p) => float3.Dot(float3.Cross(b - a, p - a), normal) * inward;
            var input = output;
            output = [];
            for (var i = 0; i < input.Count; i++)
            {
                var current = input[i];
                var next = input[(i + 1) % input.Count];
                float sc = Side(current), sn = Side(next);
                if (sc >= 0) output.Add(current);
                if (sc >= 0 != sn >= 0)
                    output.Add(current + (next - current) * (sc / (sc - sn)));
            }
        }
        return output.ToArray();
    }

    private static float Area(IReadOnlyList<float3> loop, float3 normal) => MathF.Abs(float3.Dot(Newell(loop), normal)) * .5f;

    private static float3 Newell(IReadOnlyList<float3> loop)
    {
        var normal = float3.Zero;
        for (var i = 0; i < loop.Count; i++)
        {
            var a = loop[i];
            var b = loop[(i + 1) % loop.Count];
            normal += new float3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        return normal;
    }

    /// <summary>Even-odd test of a point on a planar loop, projected along the loop's dominant normal axis.</summary>
    private static bool InsideLoop(float3[] loop, float3 normal, float3 point)
    {
        var abs = new float3(MathF.Abs(normal.X), MathF.Abs(normal.Y), MathF.Abs(normal.Z));
        float2 Project(float3 p) => abs.X >= abs.Y && abs.X >= abs.Z ? new(p.Y, p.Z) : abs.Y >= abs.Z ? new(p.X, p.Z) : new(p.X, p.Y);
        var q = Project(point);
        var inside = false;
        for (int i = 0, j = loop.Length - 1; i < loop.Length; j = i++)
        {
            var a = Project(loop[i]);
            var b = Project(loop[j]);
            if ((a.Y > q.Y) != (b.Y > q.Y) && q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }
}
