using System;
using Brutal.Numerics;
using InverseKinematics;
var r=new Random(42);
for(int i=0;i<10000;i++)
{
    float a=i<2?.4f:.1f+r.NextSingle(),b=i<2?.4f:.1f+r.NextSingle();
    var target=i==0?float3.Zero:new float3(r.NextSingle(),r.NextSingle(),r.NextSingle())*2;
    var (joint,end)=TwoBone.Solve(float3.Zero,target,i%2==0?target:float3.UnitY,a,b);
    if(!(Math.Abs(joint.Length()-a)<.0001 && Math.Abs((end-joint).Length()-b)<.0001 &&
        Math.Abs(end.Length()-Math.Clamp(target.Length(),Math.Abs(a-b),a+b))<.0001)) throw new Exception($"case {i}");
}
Console.WriteLine("10000 IK cases passed");
