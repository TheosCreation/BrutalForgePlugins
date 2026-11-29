using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Terrain;

/// <summary>Decoded, editable terrain samples in entity-local space.</summary>
public sealed class TerrainHeightfield
{
    public int Resolution { get; }
    public int Side => Resolution + 1;
    public float2 Size { get; }
    public float[] Heights { get; }
    /// <summary>RGB bytes per sample, or null when the terrain is unpainted.</summary>
    public byte[]? Colors { get; set; }

    /// <summary>
    /// Material layer weights per sample, <see cref="LayerCount"/> per sample (index <c>sample * LayerCount + layer - 1</c>), or null when
    /// unpainted. Each sample's weights sum to at most 1; the rest is the base material. Floats so slow brushes accumulate between saves.
    /// </summary>
    public float[]? Weights { get; private set; }
    public int LayerCount { get; private set; }

    /// <param name="weights">Encoded weights (see <see cref="Terrain.Weights"/>); <paramref name="cells"/> is legacy per-cell paint used without them.</param>
    public TerrainHeightfield(int resolution, float2 size, float[]? heights = null, byte[]? colors = null, byte[]? cells = null, byte[]? weights = null)
    {
        Resolution = Math.Clamp(resolution, Terrain.MinimumResolution, Terrain.MaximumResolution);
        Size = new(Math.Max(.01f, size.X), Math.Max(.01f, size.Y));
        var count = Side * Side;
        Heights = heights?.Length == count ? heights : Resample(heights, Side, 1) ?? new float[count];
        Colors = colors?.Length == count * 3 ? colors : colors == null ? null : ResampleColors(colors, Side);
        if (weights is { Length: > 1 } && weights[0] > 0 && (weights.Length - 1) % weights[0] == 0)
        {
            var layers = weights[0];
            var values = new float[weights.Length - 1];
            for (var i = 0; i < values.Length; i++) values[i] = weights[i + 1] / 255f;
            Weights = values.Length == count * layers ? values : Resample(values, Side, layers);
            LayerCount = Weights == null ? 0 : layers;
        }
        else if (cells is { Length: > 0 })
            FromCells(cells);
    }

    public static TerrainHeightfield From(Terrain terrain)
        => new(terrain.Resolution, terrain.Size, DecodeHeights(terrain.Heights), DecodeColors(terrain.Colors), DecodeColors(terrain.Paint), DecodeColors(terrain.Weights));

    /// <summary>Legacy per-cell slots to sample weights: each sample takes the share of its (up to four) cells using each layer.</summary>
    private void FromCells(byte[] cells)
    {
        var oldSide = (int)MathF.Round(MathF.Sqrt(cells.Length));
        if (oldSide < 1 || oldSide * oldSide != cells.Length) return;
        int layers = cells.Max();
        if (layers == 0) return;
        EnsureLayers(layers);
        int Slot(int x, int z) => cells[Math.Min(oldSide - 1, z * oldSide / Resolution) * oldSide + Math.Min(oldSide - 1, x * oldSide / Resolution)];
        var share = new int[layers + 1];
        for (var z = 0; z <= Resolution; z++)
        for (var x = 0; x <= Resolution; x++)
        {
            var count = 0;
            Array.Clear(share);
            for (var cz = z - 1; cz <= z; cz++)
            for (var cx = x - 1; cx <= x; cx++)
                if (cx >= 0 && cz >= 0 && cx < Resolution && cz < Resolution) { share[Slot(cx, cz)]++; count++; }
            for (var layer = 1; layer <= layers; layer++)
                Weights![(z * Side + x) * layers + layer - 1] = share[layer] / (float)count;
        }
    }

    /// <summary>Weight of <paramref name="layer"/> (0 = base material) at a sample index.</summary>
    public float Weight(int sample, int layer)
    {
        if (Weights == null) return layer == 0 ? 1 : 0;
        if (layer > LayerCount) return 0;
        if (layer > 0) return Weights[sample * LayerCount + layer - 1];
        var sum = 0f;
        for (var i = 0; i < LayerCount; i++) sum += Weights[sample * LayerCount + i];
        return Math.Max(0, 1 - sum);
    }

    /// <summary>
    /// Sets <paramref name="layer"/>'s weight (0 = base) at a sample; the other materials, base included, scale to fill the rest
    /// in their current proportions. Returns true when anything changed.
    /// </summary>
    public bool SetWeight(int sample, int layer, float value)
    {
        value = Math.Clamp(value, 0, 1);
        if (layer > 0) EnsureLayers(layer);
        if (Weights == null) return false;
        var at = sample * LayerCount;
        var sum = 0f;
        for (var i = 0; i < LayerCount; i++) sum += Weights[at + i];
        var old = layer == 0 ? Math.Max(0, 1 - sum) : Weights[at + layer - 1];
        if (MathF.Abs(old - value) < 1e-6f) return false;
        if (layer == 0)
        {
            // Only the layers can make room for (or take over from) the base.
            if (sum <= 1e-6f) return false;
            var scale = (1 - value) / sum;
            for (var i = 0; i < LayerCount; i++) Weights[at + i] *= scale;
            return true;
        }
        var rest = 1 - old;
        var factor = rest > 1e-6f ? (1 - value) / rest : 0;
        for (var i = 0; i < LayerCount; i++) Weights[at + i] = i == layer - 1 ? value : Weights[at + i] * factor;
        return true;
    }

    /// <summary>Grows the weight storage to at least <paramref name="count"/> layers (new layers start at 0).</summary>
    public void EnsureLayers(int count)
    {
        count = Math.Min(count, 254);
        if (count <= LayerCount) return;
        var samples = Side * Side;
        var grown = new float[samples * count];
        if (Weights != null)
            for (var s = 0; s < samples; s++)
                Array.Copy(Weights, s * LayerCount, grown, s * count, LayerCount);
        Weights = grown;
        LayerCount = count;
    }

    /// <summary>Drops layer <paramref name="layer"/> (1-based); its weight returns to the base and later layers shift down one.</summary>
    public void RemoveLayer(int layer)
    {
        if (Weights == null || layer < 1 || layer > LayerCount) return;
        var samples = Side * Side;
        var count = LayerCount - 1;
        if (count == 0) { ClearWeights(); return; }
        var kept = new float[samples * count];
        for (var s = 0; s < samples; s++)
        for (int i = 0, o = 0; i < LayerCount; i++)
            if (i != layer - 1) kept[s * count + o++] = Weights[s * LayerCount + i];
        Weights = kept;
        LayerCount = count;
    }

    public void ClearWeights() { Weights = null; LayerCount = 0; }

    public string EncodeWeights()
    {
        if (Weights == null || LayerCount == 0) return "";
        var bytes = new byte[Weights.Length + 1];
        bytes[0] = (byte)LayerCount;
        var painted = false;
        for (var i = 0; i < Weights.Length; i++)
            painted |= (bytes[i + 1] = (byte)Math.Clamp(MathF.Round(Weights[i] * 255), 0, 255)) != 0;
        return painted ? Convert.ToBase64String(bytes) : "";
    }

    public string EncodeHeights() => Heights.All(h => h == 0) ? "" : Convert.ToBase64String(MemoryMarshal.AsBytes(Heights.AsSpan()));
    public string EncodeColors() => Colors == null ? "" : Convert.ToBase64String(Colors);

    public static float[]? DecodeHeights(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            var bytes = Convert.FromBase64String(text);
            if (bytes.Length % 4 != 0) return null;
            var heights = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
            for (var i = 0; i < heights.Length; i++)
                if (!float.IsFinite(heights[i])) heights[i] = 0;
            return heights;
        }
        catch (FormatException) { return null; }
    }

    public static byte[]? DecodeColors(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { return null; }
    }

    /// <summary>Bilinearly resamples square sample data (with <paramref name="channels"/> values per sample) to a new side length.</summary>
    private static float[]? Resample(float[]? source, int side, int channels)
    {
        if (source == null || source.Length == 0 || source.Length % channels != 0) return null;
        var oldSide = (int)MathF.Round(MathF.Sqrt(source.Length / channels));
        if (oldSide < 2 || oldSide * oldSide * channels != source.Length) return null;
        var result = new float[side * side * channels];
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            var fx = x * (oldSide - 1f) / (side - 1); var fz = z * (oldSide - 1f) / (side - 1);
            var x0 = Math.Min((int)fx, oldSide - 2); var z0 = Math.Min((int)fz, oldSide - 2);
            var tx = fx - x0; var tz = fz - z0;
            for (var c = 0; c < channels; c++)
            {
                float At(int px, int pz) => source[(pz * oldSide + px) * channels + c];
                var top = At(x0, z0) + (At(x0 + 1, z0) - At(x0, z0)) * tx;
                var bottom = At(x0, z0 + 1) + (At(x0 + 1, z0 + 1) - At(x0, z0 + 1)) * tx;
                result[(z * side + x) * channels + c] = top + (bottom - top) * tz;
            }
        }
        return result;
    }

    private static byte[]? ResampleColors(byte[] colors, int side)
        => Resample(colors.Select(b => (float)b).ToArray(), side, 3)?.Select(v => (byte)Math.Clamp(MathF.Round(v), 0, 255)).ToArray();

    public float CellX => Size.X / Resolution;
    public float CellZ => Size.Y / Resolution;
    public float Height(int x, int z) => Heights[Math.Clamp(z, 0, Resolution) * Side + Math.Clamp(x, 0, Resolution)];
    public float3 Local(int x, int z) => new(-Size.X * .5f + x * CellX, Height(x, z), -Size.Y * .5f + z * CellZ);
    public float3 Color(int x, int z)
    {
        if (Colors == null) return float3.One;
        var i = (z * Side + x) * 3;
        return new(Colors[i] / 255f, Colors[i + 1] / 255f, Colors[i + 2] / 255f);
    }
    /// <summary>Converts local x/z to fractional grid coordinates.</summary>
    public float2 Grid(float localX, float localZ) => new((localX + Size.X * .5f) / CellX, (localZ + Size.Y * .5f) / CellZ);
    public bool Inside(float localX, float localZ)
        => MathF.Abs(localX) <= Size.X * .5f && MathF.Abs(localZ) <= Size.Y * .5f;

    /// <summary>Height under a local point, matching the rendered triangle split.</summary>
    public float HeightAt(float localX, float localZ)
    {
        var g = Grid(localX, localZ);
        var x = Math.Clamp((int)MathF.Floor(g.X), 0, Resolution - 1);
        var z = Math.Clamp((int)MathF.Floor(g.Y), 0, Resolution - 1);
        var tx = Math.Clamp(g.X - x, 0, 1); var tz = Math.Clamp(g.Y - z, 0, 1);
        float h00 = Height(x, z), h10 = Height(x + 1, z), h01 = Height(x, z + 1), h11 = Height(x + 1, z + 1);
        // Each cell splits along (x,z+1)-(x+1,z).
        return tx + tz <= 1
            ? h00 + (h10 - h00) * tx + (h01 - h00) * tz
            : h11 + (h01 - h11) * (1 - tx) + (h10 - h11) * (1 - tz);
    }

    public float3 SmoothNormal(int x, int z)
    {
        var dx = (Height(x + 1, z) - Height(x - 1, z)) / ((Math.Min(x + 1, Resolution) - Math.Max(x - 1, 0)) * CellX);
        var dz = (Height(x, z + 1) - Height(x, z - 1)) / ((Math.Min(z + 1, Resolution) - Math.Max(z - 1, 0)) * CellZ);
        return float3.Normalize(new(-dx, 1, -dz));
    }

    public (float Min, float Max) HeightRange()
    {
        float min = float.MaxValue, max = float.MinValue;
        foreach (var h in Heights) { min = Math.Min(min, h); max = Math.Max(max, h); }
        return (min, max);
    }

    /// <summary>Upward-facing (counter-clockwise from above) local triangles as sample indices.</summary>
    public IEnumerable<(int A, int B, int C)> Triangles()
    {
        for (var z = 0; z < Resolution; z++)
        for (var x = 0; x < Resolution; x++)
        {
            int i00 = z * Side + x, i10 = i00 + 1, i01 = i00 + Side, i11 = i01 + 1;
            yield return (i00, i01, i10);
            yield return (i10, i01, i11);
        }
    }

    private float3 LocalAt(int index) => Local(index % Side, index / Side);

    /// <summary>Placement of the render mesh: world matrix, normal matrix, winding and texture scale.</summary>
    private readonly struct MeshFrame
    {
        public readonly float4x4 World, NormalMatrix;
        public readonly bool Mirrored, WorldTexture;
        public readonly float Scale;
        public MeshFrame(float4x4 world, float textureScale, bool worldTexture)
        {
            World = world;
            WorldTexture = worldTexture;
            NormalMatrix = float4x4.Invert(world, out var inverse) ? float4x4.Transpose(inverse) : float4x4.Identity;
            Mirrored = world.GetDeterminant() < 0;
            Scale = Math.Max(.001f, textureScale);
        }
        public float3 Normal(float3 local) => float3.Normalize(float3.TransformNormal(local, NormalMatrix));
    }

    private SceneVertex Vertex(in MeshFrame frame, int x, int z, float3 normal)
    {
        var local = Local(x, z);
        var position = float3.Transform(local, frame.World);
        var mapped = frame.WorldTexture ? position : local;
        return new(position, normal, new(mapped.X / frame.Scale, mapped.Z / frame.Scale), Color(x, z));
    }

    /// <summary>Cells per render chunk side. Chunks are culled separately; smooth chunks also drop detail with distance.</summary>
    public const int ChunkCells = 32;
    public int ChunksPerSide => (Resolution + ChunkCells - 1) / ChunkCells;
    private SurfaceChunk[]? smoothChunks, flatChunks;

    /// <summary>
    /// Mesh layout (shared by BuildMesh and UpdateMesh): chunks of up to <see cref="ChunkCells"/> cells, row by row, each owning a
    /// contiguous vertex and index range. Smooth chunks are (w+1) x (h+1) sample grids (border samples repeat in each chunk) so the
    /// renderer can draw them at reduced detail. Flat chunks give every triangle its own three vertices.
    /// Cells split into (00,01,10) and (10,01,11), counter-clockwise from above in local space.
    /// </summary>
    public SurfaceChunk[] Chunks(bool flatShading)
    {
        ref var cached = ref flatShading ? ref flatChunks : ref smoothChunks;
        if (cached != null) return cached;
        var side = ChunksPerSide;
        var chunks = new SurfaceChunk[side * side];
        int vertex = 0, index = 0;
        for (var cz = 0; cz < side; cz++)
        for (var cx = 0; cx < side; cx++)
        {
            int w = Math.Min(ChunkCells, Resolution - cx * ChunkCells), h = Math.Min(ChunkCells, Resolution - cz * ChunkCells);
            var indices = w * h * 6;
            var vertices = flatShading ? indices : (w + 1) * (h + 1);
            chunks[cz * side + cx] = flatShading
                ? new(cx, cz, vertex, vertices, index, indices)
                : new(cx, cz, vertex, vertices, index, indices, w, h);
            vertex += vertices;
            index += indices;
        }
        return cached = chunks;
    }

    /// <summary>Writes the vertices of samples [x0..x1] x [z0..z1] into every chunk that holds them.</summary>
    private void WriteSmoothSamples(in MeshFrame frame, SceneVertex[] vertices, SurfaceChunk[] chunks, int x0, int z0, int x1, int z1)
    {
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(Resolution, x1); z1 = Math.Min(Resolution, z1);
        foreach (var chunk in chunks)
        {
            int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
            int fromX = Math.Max(x0, ox), toX = Math.Min(x1, ox + chunk.Columns);
            int fromZ = Math.Max(z0, oz), toZ = Math.Min(z1, oz + chunk.Rows);
            for (var z = fromZ; z <= toZ; z++)
            for (var x = fromX; x <= toX; x++)
                vertices[chunk.FirstVertex + (z - oz) * (chunk.Columns + 1) + (x - ox)] = Vertex(frame, x, z, frame.Normal(SmoothNormal(x, z)));
        }
    }

    /// <summary>Writes the triangles of cells [x0..x1] x [z0..z1].</summary>
    private void WriteFlatCells(in MeshFrame frame, SceneVertex[] vertices, SurfaceChunk[] chunks, int x0, int z0, int x1, int z1)
    {
        x0 = Math.Max(0, x0); z0 = Math.Max(0, z0); x1 = Math.Min(Resolution - 1, x1); z1 = Math.Min(Resolution - 1, z1);
        foreach (var chunk in chunks)
        {
            int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
            int w = Math.Min(ChunkCells, Resolution - ox), h = Math.Min(ChunkCells, Resolution - oz);
            int fromX = Math.Max(x0, ox), toX = Math.Min(x1, ox + w - 1);
            int fromZ = Math.Max(z0, oz), toZ = Math.Min(z1, oz + h - 1);
            for (var z = fromZ; z <= toZ; z++)
            for (var x = fromX; x <= toX; x++)
            {
                var at = chunk.FirstVertex + ((z - oz) * w + (x - ox)) * 6;
                FlatTriangle(frame, vertices, at, x, z, x, z + 1, x + 1, z);
                FlatTriangle(frame, vertices, at + 3, x + 1, z, x, z + 1, x + 1, z + 1);
            }
        }
    }

    private void FlatTriangle(in MeshFrame frame, SceneVertex[] vertices, int at, int ax, int az, int bx, int bz, int cx, int cz)
    {
        var a = Local(ax, az);
        var normal = frame.Normal(float3.Cross(Local(bx, bz) - a, Local(cx, cz) - a));
        vertices[at] = Vertex(frame, ax, az, normal);
        vertices[at + 1] = Vertex(frame, bx, bz, normal);
        vertices[at + 2] = Vertex(frame, cx, cz, normal);
    }

    /// <summary>
    /// Builds a chunked render mesh transformed into the supplied space. Indices stay counter-clockwise in local space;
    /// <see cref="TerrainMesh.Clockwise"/> is set when <paramref name="world"/> mirrors them.
    /// </summary>
    public TerrainMesh BuildMesh(float4x4 world, float textureScale, bool flatShading, bool worldTexture = false)
    {
        var frame = new MeshFrame(world, textureScale, worldTexture);
        var chunks = Chunks(flatShading);
        var last = chunks[^1];
        var vertices = new SceneVertex[last.FirstVertex + last.VertexCount];
        var indices = new uint[last.FirstIndex + last.IndexCount];
        if (flatShading)
        {
            WriteFlatCells(frame, vertices, chunks, 0, 0, Resolution - 1, Resolution - 1);
            for (var i = 0; i < indices.Length; i++)
                indices[i] = (uint)i;
            return new(vertices, indices, chunks, frame.Mirrored);
        }
        WriteSmoothSamples(frame, vertices, chunks, 0, 0, Resolution, Resolution);
        foreach (var chunk in chunks)
        {
            var stride = (uint)(chunk.Columns + 1);
            var at = chunk.FirstIndex;
            for (var z = 0; z < chunk.Rows; z++)
            for (var x = 0; x < chunk.Columns; x++, at += 6)
            {
                uint i00 = (uint)chunk.FirstVertex + (uint)z * stride + (uint)x, i10 = i00 + 1, i01 = i00 + stride, i11 = i01 + 1;
                indices[at] = i00;
                indices[at + 1] = i01;
                indices[at + 2] = i10;
                indices[at + 3] = i10;
                indices[at + 4] = i01;
                indices[at + 5] = i11;
            }
        }
        return new(vertices, indices, chunks, frame.Mirrored);
    }

    /// <summary>
    /// Adds material layer surfaces to a <see cref="BuildMesh"/> result: slot 0 draws every cell with the base material, and each
    /// layer 1..<paramref name="layerCount"/> is an overlay blended over it in order. A layer has its own vertex copy whose
    /// <see cref="SceneVertex.Transparency"/> carries its painted weight, so weights blend smoothly across cells and stack correctly.
    /// Every slot keeps the full mesh's chunk ranges; a layer chunk's cells with any weight are packed at the start of its range
    /// and the rest is degenerate, so repainting rewrites chunk ranges in place (see <see cref="UpdatePaint"/>). Layered terrain
    /// draws at full detail, so the overlays always match the base exactly.
    /// </summary>
    public TerrainMesh PaintLayers(TerrainMesh mesh, int layerCount)
    {
        var slots = Math.Clamp(layerCount, 0, 254) + 1;
        var indices = new uint[slots][];
        var vertices = new SceneVertex[slots][];
        var chunks = new SurfaceChunk[slots][];
        indices[0] = mesh.Indices;
        vertices[0] = mesh.Vertices;
        for (var s = 0; s < slots; s++)
        {
            if (s > 0)
            {
                indices[s] = new uint[mesh.Indices.Length];
                vertices[s] = (SceneVertex[])mesh.Vertices.Clone();
            }
            chunks[s] = mesh.Chunks.Select(c => c with { Columns = 0, Rows = 0 }).ToArray();
        }
        var painted = mesh with { SlotIndices = indices, SlotVertices = vertices, SlotChunks = chunks };
        WritePaint(painted, 0, mesh.Chunks.Length);
        return painted;
    }

    /// <summary>
    /// Opacity of layer <paramref name="layer"/>'s overlay at a sample. Layers draw in order over the base, so blending each one at
    /// weight / (base + layers up to it) leaves every material at exactly its weight.
    /// </summary>
    public float LayerOpacity(int sample, int layer)
    {
        if (Weights == null || layer < 1 || layer > LayerCount) return 0;
        var at = sample * LayerCount;
        var above = 0f;
        for (var i = layer; i < LayerCount; i++) above += Weights[at + i];
        var below = 1 - above;
        var weight = Weights[at + layer - 1];
        return below <= 1e-5f ? 0 : Math.Clamp(weight / below, 0, 1);
    }

    /// <summary>Sample index of a chunk's vertex (see <see cref="Chunks"/> for both layouts).</summary>
    private int SampleOf(in SurfaceChunk chunk, int vertex)
    {
        int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
        if (chunk.Grid)
            return (oz + vertex / (chunk.Columns + 1)) * Side + ox + vertex % (chunk.Columns + 1);
        var w = Math.Min(ChunkCells, Resolution - ox);
        var cell = vertex / 6;
        // Flat cells write corners (00,01,10) then (10,01,11).
        var corner = vertex % 6;
        int dx = corner is 2 or 3 or 5 ? 1 : 0, dz = corner is 1 or 4 or 5 ? 1 : 0;
        return (oz + cell / w + dz) * Side + ox + cell % w + dx;
    }

    /// <summary>Rewrites the layer vertices and index lists of chunks [first, first + count) from <see cref="Weights"/>.</summary>
    private void WritePaint(TerrainMesh mesh, int first, int count)
    {
        var slots = mesh.SlotIndices!.Length;
        float[]? opacity = null;
        for (var c = first; c < first + count; c++)
        {
            var chunk = mesh.Chunks[c];
            int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
            int w = Math.Min(ChunkCells, Resolution - ox), h = Math.Min(ChunkCells, Resolution - oz);
            if (opacity == null || opacity.Length < chunk.VertexCount) opacity = new float[chunk.VertexCount];
            for (var s = 1; s < slots; s++)
            {
                var vertices = mesh.SlotVertices![s];
                for (var v = 0; v < chunk.VertexCount; v++)
                {
                    opacity[v] = LayerOpacity(SampleOf(chunk, v), s);
                    vertices[chunk.FirstVertex + v] = mesh.Vertices[chunk.FirstVertex + v] with { Transparency = 1 - opacity[v] };
                }
                var used = 0;
                for (var cell = 0; cell < w * h; cell++)
                {
                    var from = chunk.FirstIndex + cell * 6;
                    var visible = false;
                    for (var k = 0; k < 6 && !visible; k++)
                        visible = opacity[mesh.Indices[from + k] - chunk.FirstVertex] > .5f / 255;
                    if (!visible) continue;
                    Array.Copy(mesh.Indices, from, mesh.SlotIndices[s], chunk.FirstIndex + used, 6);
                    used += 6;
                }
                Array.Fill(mesh.SlotIndices[s], (uint)chunk.FirstVertex, chunk.FirstIndex + used, chunk.IndexCount - used);
                mesh.SlotChunks![s][c] = mesh.SlotChunks[s][c] with { IndexCount = used };
            }
        }
    }

    /// <summary>Rewrites the layers of chunks holding samples [x0..x1] x [z0..z1]; returns the chunks' vertex and index range.</summary>
    public MeshRange UpdatePaint(TerrainMesh mesh, int x0, int z0, int x1, int z1)
    {
        if (mesh.SlotIndices == null) return default;
        int firstChunk = int.MaxValue, lastChunk = -1;
        for (var c = 0; c < mesh.Chunks.Length; c++)
        {
            var chunk = mesh.Chunks[c];
            int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
            // Border samples belong to both neighbouring chunks.
            if (x1 < ox || x0 > ox + ChunkCells || z1 < oz || z0 > oz + ChunkCells) continue;
            firstChunk = Math.Min(firstChunk, c);
            lastChunk = c;
        }
        if (lastChunk < 0) return default;
        WritePaint(mesh, firstChunk, lastChunk - firstChunk + 1);
        SurfaceChunk a = mesh.Chunks[firstChunk], b = mesh.Chunks[lastChunk];
        return new(a.FirstVertex, b.FirstVertex + b.VertexCount - a.FirstVertex, a.FirstIndex, b.FirstIndex + b.IndexCount - a.FirstIndex);
    }

    /// <summary>
    /// Refreshes a mesh from <see cref="BuildMesh"/> (same world, scale and shading) after samples in
    /// [<paramref name="x0"/>..<paramref name="x1"/>] x [<paramref name="z0"/>..<paramref name="z1"/>] changed.
    /// Recomputes only the touched samples (plus neighbours whose normals depend on them) and returns the
    /// contiguous vertex and index range of the chunks that hold them, for uploading.
    /// </summary>
    public MeshRange UpdateMesh(TerrainMesh mesh, float4x4 world, float textureScale, bool flatShading, int x0, int z0, int x1, int z1, bool worldTexture = false)
    {
        var frame = new MeshFrame(world, textureScale, worldTexture);
        var chunks = Chunks(flatShading);
        // Flat: cells touching a changed sample. Smooth: one extra sample each side, whose normals use the changed ones.
        int fromX = x0 - 1, fromZ = z0 - 1, toX = flatShading ? x1 : x1 + 1, toZ = flatShading ? z1 : z1 + 1;
        if (flatShading)
            WriteFlatCells(frame, mesh.Vertices, chunks, fromX, fromZ, toX, toZ);
        else
            WriteSmoothSamples(frame, mesh.Vertices, chunks, fromX, fromZ, toX, toZ);
        int firstVertex = int.MaxValue, endVertex = 0, firstIndex = int.MaxValue, endIndex = 0;
        foreach (var chunk in chunks)
        {
            int ox = chunk.X * ChunkCells, oz = chunk.Z * ChunkCells;
            int w = Math.Min(ChunkCells, Resolution - ox), h = Math.Min(ChunkCells, Resolution - oz);
            // Samples ox..ox+w (cells ox..ox+w-1 when flat) belong to this chunk.
            var span = flatShading ? 1 : 0;
            if (toX < ox || fromX > ox + w - span || toZ < oz || fromZ > oz + h - span)
                continue;
            firstVertex = Math.Min(firstVertex, chunk.FirstVertex);
            endVertex = Math.Max(endVertex, chunk.FirstVertex + chunk.VertexCount);
            firstIndex = Math.Min(firstIndex, chunk.FirstIndex);
            endIndex = Math.Max(endIndex, chunk.FirstIndex + chunk.IndexCount);
        }
        if (firstVertex > endVertex) return default;
        // Layer overlays copy the moved vertices (with their own opacity).
        if (mesh.SlotVertices != null && UpdatePaint(mesh, fromX, fromZ, toX + 1, toZ + 1) is { VertexCount: > 0 } layers)
        {
            firstVertex = Math.Min(firstVertex, layers.FirstVertex);
            endVertex = Math.Max(endVertex, layers.FirstVertex + layers.VertexCount);
            firstIndex = Math.Min(firstIndex, layers.FirstIndex);
            endIndex = Math.Max(endIndex, layers.FirstIndex + layers.IndexCount);
        }
        return new(firstVertex, endVertex - firstVertex, firstIndex, endIndex - firstIndex);
    }

    public IEnumerable<CollisionTriangle> CollisionTriangles(float4x4 world)
    {
        foreach (var (a, b, c) in Triangles())
            yield return new(float3.Transform(LocalAt(a), world), float3.Transform(LocalAt(b), world), float3.Transform(LocalAt(c), world));
    }

    /// <summary>Intersects a local-space ray with the surface; returns the ray parameter of the first hit.</summary>
    public bool Raycast(float3 origin, float3 direction, out float distance)
    {
        distance = 0;
        var (minHeight, maxHeight) = HeightRange();
        var min = new float3(-Size.X * .5f, minHeight - .01f, -Size.Y * .5f);
        var max = new float3(Size.X * .5f, maxHeight + .01f, Size.Y * .5f);
        var enter = 0f; var exit = float.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(direction[axis]) < 1e-8f)
            {
                if (origin[axis] < min[axis] || origin[axis] > max[axis]) return false;
                continue;
            }
            var t0 = (min[axis] - origin[axis]) / direction[axis];
            var t1 = (max[axis] - origin[axis]) / direction[axis];
            if (t0 > t1) (t0, t1) = (t1, t0);
            enter = Math.Max(enter, t0); exit = Math.Min(exit, t1);
            if (enter > exit) return false;
        }
        float Above(float t)
        {
            var p = origin + direction * t;
            return p.Y - HeightAt(p.X, p.Z);
        }
        var length = direction.Length();
        // Half-cell steps cannot jump a whole triangle; the bisection below refines the hit.
        var step = Math.Min(CellX, CellZ) * .5f / Math.Max(1e-6f, length);
        var previous = enter;
        var previousAbove = Above(enter);
        if (previousAbove <= 0) { distance = enter; return true; }
        for (var t = enter + step; ; t += step)
        {
            var current = Math.Min(t, exit);
            var above = Above(current);
            if (above <= 0)
            {
                var low = previous; var high = current;
                for (var i = 0; i < 24; i++)
                {
                    var mid = (low + high) * .5f;
                    if (Above(mid) > 0) low = mid; else high = mid;
                }
                distance = high;
                return true;
            }
            if (current >= exit) return false;
            previous = current;
        }
    }
}

/// <summary>A chunked terrain render mesh (see <see cref="TerrainHeightfield.Chunks"/>).</summary>
public sealed record TerrainMesh(SceneVertex[] Vertices, uint[] Indices, SurfaceChunk[] Chunks, bool Clockwise)
{
    /// <summary>Per material slot index lists, vertices and chunk ranges when layered (see <see cref="TerrainHeightfield.PaintLayers"/>).
    /// Slot 0 (the base) shares <see cref="Vertices"/> and <see cref="Indices"/>.</summary>
    public uint[][]? SlotIndices { get; init; }
    public SceneVertex[][]? SlotVertices { get; init; }
    public SurfaceChunk[][]? SlotChunks { get; init; }

    public MapSurface ToSurface(string material, string? entity) => new(material, Vertices, Indices) { Entity = entity, Clockwise = Clockwise, Chunks = Chunks };

    /// <summary>One surface per slot (layered: the base, then blended overlays) or the single surface; <paramref name="material"/> maps a slot to its material key.</summary>
    public MapSurface[] ToSurfaces(Func<int, string> material, string? entity) => SlotIndices == null
        ? [ToSurface(material(0), entity)]
        : SlotIndices.Select((indices, slot) => new MapSurface(material(slot), SlotVertices![slot], indices)
            { Entity = entity, Clockwise = Clockwise, Chunks = SlotChunks![slot], VertexOpacity = slot > 0 }).ToArray();
}
