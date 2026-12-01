using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Csg;

/// <summary>Authoring settings for prefab instances laid out along a local polyline.</summary>
public sealed class PrefabArray : ComponentDocument
{
    /// <summary>Template for newly placed instances.</summary>
    [JsonSerialization(Name = "prefab")]
    public GameObject? Prefab = null;
    /// <summary>Path stations in the array object's local space.</summary>
    [JsonSerialization(Name = "points")]
    public float3[] Points = [new(-2, 0, 0), new(2, 0, 0)];
    /// <summary>Distance between instances along the path.</summary>
    [JsonSerialization(Name = "spacing")]
    public float Spacing = 1;
    /// <summary>Distance along the path before the first instance.</summary>
    [JsonSerialization(Name = "offset")]
    public float Offset = 0;
    /// <summary>Adjusts the spacing so the last instance lands on the endpoint of an open path.</summary>
    [JsonSerialization(Name = "fitSpacing")]
    public bool FitSpacing = false;
    /// <summary>Joins the end of the path back to its start.</summary>
    [JsonSerialization(Name = "closed")]
    public bool Closed = false;
    /// <summary>Turns each instance's local forward direction along the path.</summary>
    [JsonSerialization(Name = "align")]
    public bool Align = true;

    /// <summary>Samples continuous distance along the path, including around corners.</summary>
    public (float3 Position, float Yaw)[] Placements()
    {
        if (Points.Length < 2 || Points.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)))
            return [];
        var segments = new List<(float3 Start, float3 Delta, float StartDistance, float Length)>();
        var length = 0f;
        for (var i = 0; i < Points.Length - (Closed ? 0 : 1); i++)
        {
            var delta = Points[(i + 1) % Points.Length] - Points[i];
            var distance = delta.Length();
            if (distance <= .0001f) continue;
            segments.Add((Points[i], delta, length, distance));
            length += distance;
        }
        if (segments.Count == 0 || !float.IsFinite(length)) return [];
        var step = float.IsFinite(Spacing) ? Math.Max(.01f, Spacing) : 1;
        var offset = float.IsFinite(Offset) ? Math.Max(0, Offset) : 0;
        if (offset > length || Closed && offset >= length) return [];
        var run = length - offset;
        var count = (int)Math.Min(512, Closed ? MathF.Ceiling(run / step) : MathF.Floor(run / step) + 1);
        if (FitSpacing && count > 1)
            step = run / (Closed ? count : count - 1);
        var result = new (float3 Position, float Yaw)[count];
        var segment = 0;
        for (var i = 0; i < count; i++)
        {
            var along = offset + i * step;
            while (segment + 1 < segments.Count && along >= segments[segment + 1].StartDistance)
                segment++;
            var (start, delta, at, distance) = segments[segment];
            result[i] = (start + delta * Math.Clamp((along - at) / distance, 0, 1), MathF.Atan2(delta.X, delta.Z));
        }
        return result;
    }
}
