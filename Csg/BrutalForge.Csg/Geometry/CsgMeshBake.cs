using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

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
        var projection = new SceneTextureProjection(textureFrame ?? float4x4.Identity, textureScale);
        var triangles = solid.Triangulate();
        var vertices = new SceneVertex[triangles.Count * 3];
        var indices = new uint[triangles.Count * 3];
        for (var i = 0; i < triangles.Count; i++)
        {
            var triangle = triangles[i];
            for (var corner = 0; corner < 3; corner++)
            {
                var position = corner == 0 ? triangle.A : corner == 1 ? triangle.B : triangle.C;
                var uv = projection.Project(position, triangle.Normal);
                vertices[i * 3 + corner] = new SceneVertex(position, triangle.Normal, uv, float3.One);
                indices[i * 3 + corner] = (uint)(i * 3 + corner);
            }
        }
        return new GameMesh(vertices, [indices]);
    }

}
