using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// Bakes a CSG solid into a renderable <see cref="GameMesh"/> with flat shading and
/// tri-planar texture coordinates. Editor Apply and load-time emission both use this.
/// </summary>
public static class CsgMeshBake
{
    /// <param name="textureScale">World units per texture repeat.</param>
    /// <param name="textureFrame">World-to-texture-space transform (a brush's inverse transform for object-space textures).</param>
    public static GameMesh Build(CsgSolid solid, float textureScale = 1, float4x4? textureFrame = null)
    {
        var scale = textureScale > 1e-4f && float.IsFinite(textureScale) ? 1 / textureScale : 1;
        var triangles = solid.Triangulate();
        var vertices = new SceneVertex[triangles.Count * 3];
        var indices = new uint[triangles.Count * 3];
        for (var i = 0; i < triangles.Count; i++)
        {
            var triangle = triangles[i];
            for (var corner = 0; corner < 3; corner++)
            {
                var position = corner == 0 ? triangle.A : corner == 1 ? triangle.B : triangle.C;
                var uv = textureFrame is { } frame
                    ? Project(float3.Transform(position, frame), float3.TransformNormal(triangle.Normal, frame))
                    : Project(position, triangle.Normal);
                vertices[i * 3 + corner] = new SceneVertex(position, triangle.Normal, uv * scale, float3.One);
                indices[i * 3 + corner] = (uint)(i * 3 + corner);
            }
        }
        return new GameMesh(vertices, [indices]);
    }

    private static float2 Project(float3 position, float3 normal)
    {
        var x = MathF.Abs(normal.X);
        var y = MathF.Abs(normal.Y);
        var z = MathF.Abs(normal.Z);
        // Walls keep V vertical: an X-facing wall maps (Z, Y), like a Z-facing wall's (X, Y). Mapping (Y, Z) turned
        // the texture on its side, so bricks ran up and down on every X-facing wall.
        if (x >= y && x >= z)
            return new(position.Z, position.Y);
        if (y >= x && y >= z)
            return new(position.X, position.Z);
        return new(position.X, position.Y);
    }
}
