using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace InverseKinematics;

/// <summary>Local-space rig preview. Pole is a point in the bend plane.</summary>
public sealed class InverseKinematicsComponent : ComponentDocument
{
    public const string TypeId = "InverseKinematics.Component";
    public float Upper = .32f;
    public float Lower = .29f;
    public float3 Target = new(0,0,-.5f);
    public float3 Pole = new(-.3f,-.5f,0);
}

/// <summary>Analytic two-link solver in any common coordinate space.</summary>
public static class TwoBone
{
    public static (float3 Joint, float3 End) Solve(float3 root, float3 target, float3 pole, float upper, float lower)
    {
        if (!(upper > 0 && lower > 0)) throw new ArgumentOutOfRangeException(nameof(upper));
        var delta = target-root;
        float distance = delta.Length();
        var axis = distance > 1e-6f ? delta/distance : float3.UnitZ;
        float d = Math.Clamp(distance, MathF.Abs(upper-lower), upper+lower);
        var bend = pole-root;
        bend -= axis*float3.Dot(axis,bend);
        if (bend.LengthSquared()<1e-10f)
            bend = float3.Cross(axis,MathF.Abs(axis.Y)<.9f ? float3.UnitY : float3.UnitX);
        float along = d==0 ? 0 : (d*d+(upper-lower)*(upper+lower))/(2*d);
        float height = MathF.Sqrt(MathF.Max(0,upper*upper-along*along));
        return (root+axis*along+float3.Normalize(bend)*height, root+axis*d);
    }
}
