using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Box3DNative = Brutal.Box3DApi.Box3D;
using Brutal.Box3DApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Physics.Box3D;

internal sealed unsafe class Box3DWorld : IPhysicsWorld3D, IPhysicsWorld3DBodies, IPhysicsWorld3DQueries, IPhysicsWorld3DCharacters, IPhysicsWorld3DJoints
{
    private float CastCharacterMover(float3 origin, b3Capsule* capsule, float3 translation, PhysicsBodyId3D ignored, uint? layerMask = null)
    {
        var value = ignored.Value;
        return Box3DNative.b3World_CastMover(world, ToNative(origin), capsule, ToNative(translation), QueryFilter(layerMask), &FilterCharacterMover, &value);
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte FilterCharacterMover(b3ShapeId shape, void* context) =>
        PublicId(Box3DNative.b3Shape_GetBody(shape)).Value == *(ulong*)context ? (byte)0 : (byte)1;
    public IDisposable CreateHinge(PhysicsHingeDefinition3D definition)
    {
        var moving = bodies[definition.Body.Value].Body;
        var ownsAnchor = definition.ConnectedBody == default;
        var fixedBodyDefinition = Box3DNative.b3DefaultBodyDef();
        var connected = ownsAnchor ? Box3DNative.b3CreateBody(world, &fixedBodyDefinition) : bodies[definition.ConnectedBody.Value].Body;
        var nativeFrameRotation = Box3DNative.b3ComputeQuatBetweenUnitVectors(ToNative(float3.UnitZ), ToNative(definition.Axis));
        var frameRotation = new floatQuat(nativeFrameRotation.v.x, nativeFrameRotation.v.y, nativeFrameRotation.v.z, nativeFrameRotation.s);
        b3Transform Frame(b3BodyId body)
        {
            var nativeRotation = Box3DNative.b3Body_GetRotation(body);
            var bodyRotation = new floatQuat(nativeRotation.v.x, nativeRotation.v.y, nativeRotation.v.z, nativeRotation.s);
            var localRotation = floatQuat.Inverse(bodyRotation) * frameRotation;
            return new() { p = Box3DNative.b3Body_GetLocalPoint(body, ToNative(definition.Anchor)), q = ToNative(localRotation) };
        }
        var settings = Box3DNative.b3DefaultRevoluteJointDef();
        settings.@base.bodyIdA = connected;
        settings.@base.bodyIdB = moving;
        settings.@base.collideConnected = 0;
        settings.@base.localFrameA = Frame(connected);
        settings.@base.localFrameB = Frame(moving);
        settings.enableLimit = definition.UseLimits ? (byte)1 : (byte)0;
        settings.lowerAngle = definition.MinimumAngle;
        settings.upperAngle = definition.MaximumAngle;
        settings.enableSpring = definition.UseSpring ? (byte)1 : (byte)0;
        settings.hertz = definition.SpringFrequency;
        settings.dampingRatio = definition.SpringDamping;
        settings.targetAngle = definition.TargetAngle;
        var previousSleepThreshold = Box3DNative.b3Body_GetSleepThreshold(moving);
        if (definition.UseSpring) Box3DNative.b3Body_SetSleepThreshold(moving, .001f);
        var joint = Box3DNative.b3CreateRevoluteJoint(world, &settings);
        return new PhysicsLease(() =>
        {
            if (disposed) return;
            if (Box3DNative.b3Joint_IsValid(joint) != 0) Box3DNative.b3DestroyJoint(joint, 1);
            if (definition.UseSpring && Box3DNative.b3Body_IsValid(moving) != 0)
                Box3DNative.b3Body_SetSleepThreshold(moving, previousSleepThreshold);
            if (ownsAnchor) Box3DNative.b3DestroyBody(connected);
        });
    }
    private sealed class PhysicsLease(Action release) : IDisposable
    {
        private Action? release = release;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
    private readonly record struct BodyPair(PhysicsBodyId3D Body1, PhysicsBodyId3D Body2)
    {
        public static BodyPair Create(PhysicsBodyId3D first, PhysicsBodyId3D second)
            => first.Value <= second.Value ? new(first, second) : new(second, first);
    }

    private readonly record struct ContactSnapshot(float3 Point, float3 Normal, float PenetrationDepth, bool IsTrigger);

    private sealed class BodyRecord(b3BodyId body, b3ShapeId shape, bool sensor, b3MeshData* mesh, PhysicsShapeDefinition3D shapeDefinition, bool queryOnly)
    {
        public readonly b3BodyId Body = body;
        public b3ShapeId Shape = shape;
        public bool IsSensor = sensor;
        public b3MeshData* Mesh = mesh;
        public PhysicsShapeDefinition3D ShapeDefinition = shapeDefinition;
        public readonly bool QueryOnly = queryOnly;
        public int Layer;
    }

    private sealed class CharacterRecord(PhysicsCharacterSettings3D settings, float3 position)
    {
        public readonly Dictionary<PhysicsBodyId3D, (float3 Point, float3 Normal)> MovementContacts = [];
        public PhysicsCharacterSettings3D Settings = settings;
        public PhysicsCharacterState3D State = new(position, float3.Zero, false, float3.Zero, default);
        public readonly HashSet<PhysicsBodyId3D> Contacts = [];
    }

    private struct RayCastContext
    {
        public PhysicsBodyId3D IgnoredBody;
        public PhysicsQueryHit3D Hit;
        public float MaxFraction;
        public byte HasHit;
        public byte IncludeSensors;
        public ulong* QueryOnlyBodies;
        public int QueryOnlyCount;
        public byte QueryOnlyOnly;
    }

    private struct PlaneHit
    {
        public b3PlaneResult Result;
        public PhysicsBodyId3D Body;
    }

    private struct PlaneCollector
    {
        public PlaneHit* Results;
        public int Count;
        public int Capacity;
        public PhysicsBodyId3D IgnoredBody;
        public byte IncludeSensors;
        public ulong* QueryOnlyBodies;
        public int QueryOnlyCount;
        public byte QueryOnlyOnly;
    }

    private struct OverlapCollector
    {
        public PhysicsBodyId3D* Results;
        public int Count;
        public int Capacity;
        public float3 Center;
        public float RadiusSquared;
        public byte IncludeSensors;
        public ulong* QueryOnlyBodies;
        public int QueryOnlyCount;
        public byte QueryOnlyOnly;
    }

    private readonly Dictionary<ulong, BodyRecord> bodies = [];
    private readonly Dictionary<PhysicsBodyId3D, bool> contactBodies = [];
    private readonly Dictionary<BodyPair, ContactSnapshot> activeContacts = [];
    private readonly Dictionary<PhysicsCharacterId3D, CharacterRecord> characters = [];
    private b3WorldId world;
    private readonly float3 gravity;
    private Action<PhysicsWorldContact3D>? contactChanged;
    private ulong nextCharacterId;
    private bool disposed;

    public PhysicsBackend3D Backend => PhysicsBackend3D.Box3D;
    public PhysicsWorldCapabilities3D Capabilities => PhysicsWorldCapabilities3D.RigidBodies | PhysicsWorldCapabilities3D.StaticGeometry | PhysicsWorldCapabilities3D.SceneContacts | PhysicsWorldCapabilities3D.TriggerContacts | PhysicsWorldCapabilities3D.ShapeQueries | PhysicsWorldCapabilities3D.CharacterControllers;
    public event Action<PhysicsWorldContact3D>? ContactChanged
    {
        add => contactChanged += value;
        remove => contactChanged -= value;
    }
    public event Action<PhysicsCharacterContact3D>? CharacterContactChanged;

    private readonly PhysicsLayerSettings layerSettings = PhysicsLayerSettings.Current.Clone();
    // Set while a character moves or refreshes contacts so every internal query uses the character's collision mask.
    private b3QueryFilter? characterFilter;

    public Box3DWorld(float3 gravity)
    {
        ValidateVector(gravity, nameof(gravity));
        this.gravity = gravity;
        var definition = Box3DNative.b3DefaultWorldDef();
        definition.gravity = ToNative(gravity);
        world = Box3DNative.b3CreateWorld(&definition);
        if (Box3DNative.b3World_IsValid(world) == 0)
            throw new InvalidOperationException("Box3D failed to create a valid 3D world.");
    }

    public void StepSimulation(float deltaTime)
    {
        ThrowIfDisposed();
        ValidateDeltaTime(deltaTime);
        Box3DNative.b3World_Step(world, deltaTime, 4);
        DrainContacts();
    }

    public PhysicsBodyId3D CreateBody(PhysicsBodyDefinition3D definition)
    {
        ThrowIfDisposed();
        ValidateVector(definition.Position, nameof(definition));
        ValidateShape(definition.Shape);
        var bodyDefinition = Box3DNative.b3DefaultBodyDef();
        bodyDefinition.type = definition.MotionType switch
        {
            PhysicsMotionType3D.Static => b3BodyType.b3_staticBody,
            PhysicsMotionType3D.Kinematic => b3BodyType.b3_kinematicBody,
            PhysicsMotionType3D.Dynamic => b3BodyType.b3_dynamicBody,
            _ => throw new ArgumentOutOfRangeException(nameof(definition), "Unknown 3D body motion type.")
        };
        bodyDefinition.position = ToNative(definition.Position);
        bodyDefinition.rotation = ToNative(definition.Rotation);
        bodyDefinition.enableContactRecycling = 0;
        if (definition.QueryOnly)
            bodyDefinition.type = b3BodyType.b3_staticBody;
        var body = Box3DNative.b3CreateBody(world, &bodyDefinition);
        if (Box3DNative.b3Body_IsValid(body) == 0)
            throw new InvalidOperationException("Box3D failed to create a body.");

        try
        {
            var shapeDefinition = CreateShapeDefinition(definition.Shape with
            {
                IsSensor = definition.Shape.IsSensor || definition.QueryOnly
            }, definition.Layer);
            b3ShapeId shape;
            switch (definition.Shape.Type)
            {
                case PhysicsShapeType3D.Box:
                    {
                        var hull = Box3DNative.b3MakeBoxHull(definition.Shape.HalfExtents.X, definition.Shape.HalfExtents.Y, definition.Shape.HalfExtents.Z);
                        shape = Box3DNative.b3CreateHullShape(body, &shapeDefinition, &hull.@base);
                        break;
                    }
                case PhysicsShapeType3D.Sphere:
                    {
                        var sphere = new b3Sphere { radius = definition.Shape.Radius };
                        shape = Box3DNative.b3CreateSphereShape(body, &shapeDefinition, &sphere);
                        break;
                    }
                case PhysicsShapeType3D.Capsule:
                    {
                        var halfSegment = definition.Shape.Height * .5f - definition.Shape.Radius;
                        var capsule = new b3Capsule
                        {
                            center1 = new b3Vec3 { y = -halfSegment },
                            center2 = new b3Vec3 { y = halfSegment },
                            radius = definition.Shape.Radius
                        };
                        shape = Box3DNative.b3CreateCapsuleShape(body, &shapeDefinition, &capsule);
                        break;
                    }
                default:
                    throw new ArgumentOutOfRangeException(nameof(definition), "Unknown 3D shape type.");
            }
            if (Box3DNative.b3Shape_IsValid(shape) == 0)
                throw new InvalidOperationException("Box3D failed to create a body shape.");
            var bodyId = PublicId(body);
            bodies.Add(bodyId.Value, new(body, shape, definition.Shape.IsSensor || definition.QueryOnly, null, definition.Shape, definition.QueryOnly) { Layer = PhysicsLayerSettings.Clamp(definition.Layer) });
            return bodyId;
        }
        catch
        {
            Box3DNative.b3DestroyBody(body);
            throw;
        }
    }

    public PhysicsBodyId3D[] CreateStaticGeometry3D(IEnumerable<CollisionTriangle> triangles)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(triangles);
        var created = new List<PhysicsBodyId3D>();
        try
        {
            foreach (var chunk in triangles.GroupBy(triangle => PhysicsLayerSettings.Clamp(triangle.Layer)).SelectMany(group => group.Chunk(16384)))
                created.Add(CreateStaticMesh(chunk));
            return created.ToArray();
        }
        catch
        {
            foreach (var bodyId in created)
                DestroyBody(bodyId);
            throw;
        }
    }

    public PhysicsBodyId3D[] CreateKinematicGeometry3D(IEnumerable<CollisionTriangle> triangles, float3 position, floatQuat rotation)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(triangles);
        ValidateVector(position, nameof(position));
        var created = new List<PhysicsBodyId3D>();
        try
        {
            foreach (var chunk in triangles.GroupBy(triangle => PhysicsLayerSettings.Clamp(triangle.Layer)).SelectMany(group => group.Chunk(16384)))
            {
                var bodyId = CreateStaticMesh(chunk);
                var body = NativeBody(bodyId);
                Box3DNative.b3Body_SetType(body, b3BodyType.b3_kinematicBody);
                Box3DNative.b3Body_SetTransform(body, ToNative(position), ToNative(rotation));
                created.Add(bodyId);
            }
            return created.ToArray();
        }
        catch
        {
            foreach (var bodyId in created)
                DestroyBody(bodyId);
            throw;
        }
    }

    public PhysicsBodyId3D CreateDynamicGeometry3D(IEnumerable<IReadOnlyCollection<float3>> convexHulls, PhysicsDynamicGeometryDefinition3D definition)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(convexHulls);
        ValidateVector(definition.Position, nameof(definition));
        if (!float.IsFinite(definition.Mass) || definition.Mass <= 0)
            throw new ArgumentOutOfRangeException(nameof(definition));
        var bodyDefinition = Box3DNative.b3DefaultBodyDef();
        bodyDefinition.type = b3BodyType.b3_dynamicBody;
        bodyDefinition.position = ToNative(definition.Position);
        bodyDefinition.rotation = ToNative(definition.Rotation);
        bodyDefinition.linearDamping = Math.Max(0, definition.LinearDamping);
        bodyDefinition.angularDamping = Math.Max(0, definition.AngularDamping);
        bodyDefinition.gravityScale = definition.GravityFactor;
        var body = Box3DNative.b3CreateBody(world, &bodyDefinition);
        if (Box3DNative.b3Body_IsValid(body) == 0)
            throw new InvalidOperationException("Box3D failed to create a dynamic geometry body.");
        try
        {
            var shapeDefinition = CreateShapeDefinition(new(PhysicsShapeType3D.Box, float3.One, 0, 0, false, definition.Mass, definition.Friction), definition.Layer);
            b3ShapeId firstShape = default;
            var created = 0;
            foreach (var points in convexHulls)
            {
                if (points.Count < 4)
                    throw new ArgumentException("A dynamic convex hull requires at least four points.", nameof(convexHulls));
                var nativePoints = points.Select(point => { ValidateVector(point, nameof(convexHulls)); return ToNative(point); }).ToArray();
                fixed (b3Vec3* pointPointer = nativePoints)
                {
                    var hull = Box3DNative.b3CreateHull(pointPointer, nativePoints.Length, 64);
                    if (hull == null)
                        throw new InvalidOperationException("Box3D failed to create a dynamic convex hull.");
                    try
                    {
                        var shape = Box3DNative.b3CreateHullShape(body, &shapeDefinition, hull);
                        if (Box3DNative.b3Shape_IsValid(shape) == 0)
                            throw new InvalidOperationException("Box3D failed to attach a dynamic convex hull.");
                        if (created++ == 0)
                            firstShape = shape;
                    }
                    finally { Box3DNative.b3DestroyHull(hull); }
                }
            }
            if (created == 0)
                throw new ArgumentException("Dynamic geometry requires at least one convex hull.", nameof(convexHulls));
            // The authored value is total body mass, not hull density.
            var mass = Box3DNative.b3Body_GetMassData(body);
            var massScale = definition.Mass / mass.mass;
            mass.mass = definition.Mass;
            mass.inertia.cx = ToNative(FromNative(mass.inertia.cx) * massScale);
            mass.inertia.cy = ToNative(FromNative(mass.inertia.cy) * massScale);
            mass.inertia.cz = ToNative(FromNative(mass.inertia.cz) * massScale);
            Box3DNative.b3Body_SetMassData(body, mass);
            var bodyId = PublicId(body);
            bodies.Add(bodyId.Value, new(body, firstShape, false, null, new(PhysicsShapeType3D.Box, float3.One, 0, 0, false, definition.Mass, definition.Friction), false) { Layer = PhysicsLayerSettings.Clamp(definition.Layer) });
            return bodyId;
        }
        catch { Box3DNative.b3DestroyBody(body); throw; }
    }

    public PhysicsBodyState3D GetBodyState(PhysicsBodyId3D bodyId)
    {
        var body = NativeBody(bodyId);
        var position = Box3DNative.b3Body_GetPosition(body);
        var rotation = Box3DNative.b3Body_GetRotation(body);
        return new(FromNative(position), new(rotation.v.x, rotation.v.y, rotation.v.z, rotation.s), FromNative(Box3DNative.b3Body_GetLinearVelocity(body)));
    }

    public void SetBodyLinearVelocity(PhysicsBodyId3D bodyId, float3 velocity)
    {
        ThrowIfDisposed();
        ValidateVector(velocity, nameof(velocity));
        Box3DNative.b3Body_SetLinearVelocity(NativeBody(bodyId), ToNative(velocity));
    }

    public void SetBodyPose(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, bool activate = true)
    {
        ThrowIfDisposed();
        ValidateVector(position, nameof(position));
        var body = NativeBody(bodyId);
        Box3DNative.b3Body_SetTransform(body, ToNative(position), ToNative(rotation));
        if (activate)
            Box3DNative.b3Body_SetAwake(body, 1);
    }

    public void MoveKinematicBody(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, float deltaTime)
    {
        ThrowIfDisposed();
        ValidateVector(position, nameof(position));
        ValidateDeltaTime(deltaTime);
        var body = NativeBody(bodyId);
        if (Box3DNative.b3Body_GetType(body) != b3BodyType.b3_kinematicBody)
            throw new InvalidOperationException("Only kinematic bodies can be moved through the kinematic operation.");
        var target = new b3Transform { p = ToNative(position), q = ToNative(rotation) };
        Box3DNative.b3Body_SetTargetTransform(body, target, deltaTime, 1);
    }

    public void SetBodyEnabled(PhysicsBodyId3D bodyId, bool enabled, bool activate = true)
    {
        ThrowIfDisposed();
        var body = NativeBody(bodyId);
        if ((Box3DNative.b3Body_IsEnabled(body) != 0) == enabled)
            return;
        if (enabled)
            Box3DNative.b3Body_Enable(body);
        else
            Box3DNative.b3Body_Disable(body);
        if (enabled && activate)
            Box3DNative.b3Body_SetAwake(body, 1);
    }

    public void SetBodyShape(PhysicsBodyId3D bodyId, PhysicsShapeDefinition3D shapeDefinition, bool activate = true)
    {
        ThrowIfDisposed();
        ValidateShape(shapeDefinition);
        var body = NativeBody(bodyId);
        var record = bodies[bodyId.Value];
        if (record.Mesh != null)
            throw new NotSupportedException("Static mesh body shapes cannot be replaced.");
        if (record.IsSensor != shapeDefinition.IsSensor)
            throw new NotSupportedException("Changing a body's sensor status requires recreating its body.");
        switch (shapeDefinition.Type)
        {
            case PhysicsShapeType3D.Box:
                {
                    var hull = Box3DNative.b3MakeBoxHull(shapeDefinition.HalfExtents.X, shapeDefinition.HalfExtents.Y, shapeDefinition.HalfExtents.Z);
                    Box3DNative.b3Shape_SetHull(record.Shape, &hull.@base);
                    break;
                }
            case PhysicsShapeType3D.Sphere:
                {
                    var sphere = new b3Sphere { radius = shapeDefinition.Radius };
                    Box3DNative.b3Shape_SetSphere(record.Shape, &sphere);
                    break;
                }
            case PhysicsShapeType3D.Capsule:
                {
                    var capsule = CreateCapsule(shapeDefinition.Radius, shapeDefinition.Height);
                    Box3DNative.b3Shape_SetCapsule(record.Shape, &capsule);
                    break;
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(shapeDefinition));
        }
        Box3DNative.b3Shape_SetDensity(record.Shape, shapeDefinition.Density, 1);
        Box3DNative.b3Shape_SetFriction(record.Shape, shapeDefinition.Friction);
        Box3DNative.b3Shape_SetRestitution(record.Shape, shapeDefinition.Restitution);
        Box3DNative.b3Body_ApplyMassFromShapes(body);
        record.ShapeDefinition = shapeDefinition;
        if (activate)
            Box3DNative.b3Body_SetAwake(body, 1);
    }

    public PhysicsMotionType3D GetBodyMotionType(PhysicsBodyId3D bodyId)
        => Box3DNative.b3Body_GetType(NativeBody(bodyId)) switch
        {
            b3BodyType.b3_staticBody => PhysicsMotionType3D.Static,
            b3BodyType.b3_kinematicBody => PhysicsMotionType3D.Kinematic,
            b3BodyType.b3_dynamicBody => PhysicsMotionType3D.Dynamic,
            _ => throw new InvalidOperationException("Box3D returned an unknown body motion type.")
        };

    public int GetBodyLayer(PhysicsBodyId3D bodyId)
    {
        NativeBody(bodyId);
        return bodies[bodyId.Value].Layer;
    }

    public bool IsSensor(PhysicsBodyId3D bodyId)
    {
        NativeBody(bodyId);
        var record = bodies[bodyId.Value];
        return record.IsSensor;
    }

    public void ApplyImpulse(PhysicsBodyId3D bodyId, float3 impulse)
    {
        ThrowIfDisposed();
        ValidateVector(impulse, nameof(impulse));
        Box3DNative.b3Body_ApplyLinearImpulseToCenter(NativeBody(bodyId), ToNative(impulse), 1);
    }

    public void ApplyImpulseAtPoint(PhysicsBodyId3D bodyId, float3 impulse, float3 point)
    {
        ThrowIfDisposed();
        ValidateVector(impulse, nameof(impulse));
        ValidateVector(point, nameof(point));
        Box3DNative.b3Body_ApplyLinearImpulse(NativeBody(bodyId), ToNative(impulse), ToNative(point), 1);
    }

    public void DestroyBody(PhysicsBodyId3D bodyId)
    {
        ThrowIfDisposed();
        var body = NativeBody(bodyId);
        var record = bodies[bodyId.Value];
        UnregisterContactBody(bodyId);
        bodies.Remove(bodyId.Value);
        Box3DNative.b3DestroyBody(body);
        if (record.Mesh != null)
            Box3DNative.b3DestroyMesh(record.Mesh);
    }

    public bool Raycast(PhysicsRay3D ray, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ThrowIfDisposed();
        ValidateVector(ray.Origin, nameof(ray));
        ValidateVector(ray.Translation, nameof(ray));
        ValidateIgnoredBody(ignoredBody);
        if (LengthSquared(ray.Translation) <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(ray), "A ray translation must have non-zero length.");
        var queryIds = queryOnlyOnly ? bodies.Where(pair => pair.Value.QueryOnly).Select(pair => pair.Key).ToArray() : [];
        var filter = QueryFilter(layerMask);
        fixed (ulong* queryPointer = queryIds)
        {
            var context = new RayCastContext { IgnoredBody = ignoredBody, MaxFraction = 1, IncludeSensors = includeSensors ? (byte)1 : (byte)0, QueryOnlyBodies = queryPointer, QueryOnlyCount = queryIds.Length, QueryOnlyOnly = queryOnlyOnly ? (byte)1 : (byte)0 };
            Box3DNative.b3World_CastRay(world, ToNative(ray.Origin), ToNative(ray.Translation), filter, &RayCastCallback, &context);
            hit = context.Hit;
            return context.HasHit != 0;
        }
    }

    public PhysicsQueryHit3D[] RaycastAll(PhysicsRay3D ray, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var hits = new List<PhysicsQueryHit3D>();
        var disabled = new List<PhysicsBodyId3D>();
        try
        {
            while (Raycast(ray, out var hit, ignoredBody, includeSensors, queryOnlyOnly, layerMask))
            {
                hits.Add(hit);
                SetBodyEnabled(hit.Body, false, false);
                disabled.Add(hit.Body);
            }
        }
        finally { foreach (var body in disabled) SetBodyEnabled(body, true, false); }
        return hits.OrderBy(hit => hit.Fraction).ToArray();
    }

    public bool CapsuleCast(float3 origin, float radius, float height, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ThrowIfDisposed();
        ValidateVector(origin, nameof(origin));
        ValidateVector(translation, nameof(translation));
        ValidateIgnoredBody(ignoredBody);
        ValidateCapsule(radius, height);
        if (LengthSquared(translation) <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(translation), "A capsule cast translation must have non-zero length.");
        var capsule = CreateCapsule(radius, height);
        var fraction = CastCharacterMover(origin, &capsule, translation, ignoredBody, layerMask);
        if (!float.IsFinite(fraction) || fraction >= 1)
        {
            hit = default;
            return false;
        }
        var hitOrigin = origin + translation * Math.Clamp(fraction, 0, 1);
        Span<PlaneHit> planes = stackalloc PlaneHit[32];
        var count = CollectPlanes(hitOrigin, ref capsule, planes, ignoredBody, includeSensors, queryOnlyOnly, layerMask);
        for (var i = 0; i < count; i++)
        {
            var candidate = planes[i];
            if (candidate.Body.Value == 0)
                continue;
            hit = new(candidate.Body, hitOrigin + FromNative(candidate.Result.point), FromNative(candidate.Result.plane.normal), Math.Clamp(fraction, 0, 1));
            return true;
        }
        hit = default;
        return false;
    }

    public bool SphereCast(float3 origin, float radius, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
        => CapsuleCast(origin, radius, radius * 2, translation, out hit, ignoredBody, includeSensors, queryOnlyOnly, layerMask);

    public PhysicsBodyId3D[] OverlapSphere(float3 center, float radius, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ThrowIfDisposed();
        ValidateVector(center, nameof(center));
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        var results = new PhysicsBodyId3D[32];
        var bounds = new b3AABB
        {
            lowerBound = ToNative(center - new float3(radius)),
            upperBound = ToNative(center + new float3(radius))
        };
        int count;
        var queryIds = queryOnlyOnly ? bodies.Where(pair => pair.Value.QueryOnly).Select(pair => pair.Key).ToArray() : [];
        while (true)
        {
            fixed (PhysicsBodyId3D* resultPointer = results)
            fixed (ulong* queryPointer = queryIds)
            {
                var collector = new OverlapCollector { Results = resultPointer, Capacity = results.Length, Center = center, RadiusSquared = radius * radius, IncludeSensors = includeSensors ? (byte)1 : (byte)0, QueryOnlyBodies = queryPointer, QueryOnlyCount = queryIds.Length, QueryOnlyOnly = queryOnlyOnly ? (byte)1 : (byte)0 };
                Box3DNative.b3World_OverlapAABB(world, bounds, QueryFilter(layerMask), &OverlapCallback, &collector);
                count = collector.Count;
            }
            if (count < results.Length)
                break;
            Array.Resize(ref results, checked(results.Length * 2));
        }
        return results.AsSpan(0, count).ToArray();
    }

    public PhysicsCharacterId3D CreateCharacter(PhysicsCharacterSettings3D settings, float3 position)
    {
        ThrowIfDisposed();
        ValidateCharacterSettings(settings);
        ValidateVector(position, nameof(position));
        var id = new PhysicsCharacterId3D(Backend, checked(++nextCharacterId));
        var record = new CharacterRecord(settings, position);
        characters.Add(id, record);
        UpdateCharacterContacts(id, record);
        return id;
    }

    public PhysicsCharacterState3D GetCharacterState(PhysicsCharacterId3D characterId)
    {
        ThrowIfDisposed();
        return Character(characterId).State;
    }

    public void SetCharacterVelocity(PhysicsCharacterId3D characterId, float3 velocity)
    {
        ThrowIfDisposed();
        ValidateVector(velocity, nameof(velocity));
        Character(characterId).State = Character(characterId).State with
        {
            Velocity = velocity
        };
    }

    public void SetCharacterPosition(PhysicsCharacterId3D characterId, float3 position, bool refreshContacts = true)
    {
        ThrowIfDisposed();
        ValidateVector(position, nameof(position));
        Character(characterId).MovementContacts.Clear();
        var record = Character(characterId);
        record.State = record.State with
        {
            Position = position,
            IsGrounded = false,
            GroundBody = default,
            GroundNormal = float3.Zero,
            GroundVelocity = float3.Zero
        };
        if (refreshContacts)
        {
            UpdateCharacterGround(record);
            UpdateCharacterContacts(characterId, record);
        }
    }

    public bool SetCharacterShape(PhysicsCharacterId3D characterId, float radius, float height, float minimumPenetrationDepth = .02f)
    {
        var previous = characterFilter;
        characterFilter = CharacterQueryFilter(Character(characterId).Settings.Layer);
        try
        {
            return SetCharacterShapeCore(characterId, radius, height, minimumPenetrationDepth);
        }
        finally { characterFilter = previous; }
    }

    private bool SetCharacterShapeCore(PhysicsCharacterId3D characterId, float radius, float height, float minimumPenetrationDepth)
    {
        ThrowIfDisposed();
        ValidateCapsule(radius, height);
        if (!float.IsFinite(minimumPenetrationDepth) || minimumPenetrationDepth < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumPenetrationDepth));
        var record = Character(characterId);
        if (height > record.Settings.Height)
        {
            var capsule = CreateCapsule(radius, height);
            Span<PlaneHit> collisions = stackalloc PlaneHit[16];
            if (CollectPlanes(record.State.Position, ref capsule, collisions, default, false) > 0)
                return false;
        }
        record.Settings = record.Settings with
        {
            Radius = radius,
            Height = height
        };
        return true;
    }

    public PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime)
        => MoveCharacter(characterId, desiredVelocity, deltaTime, gravity, Character(characterId).Settings.StepHeight, Character(characterId).Settings.GroundSnapDistance);

    public PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime, float3 moveGravity, float stepHeight, float groundSnapDistance, bool integrateGravity = true)
    {
        var previous = characterFilter;
        characterFilter = CharacterQueryFilter(Character(characterId).Settings.Layer);
        try
        {
            return MoveCharacterCore(characterId, desiredVelocity, deltaTime, moveGravity, stepHeight, groundSnapDistance, integrateGravity);
        }
        finally { characterFilter = previous; }
    }

    private PhysicsCharacterState3D MoveCharacterCore(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime, float3 moveGravity, float stepHeight, float groundSnapDistance, bool integrateGravity)
    {
        ThrowIfDisposed();
        ValidateDeltaTime(deltaTime);
        ValidateVector(desiredVelocity, nameof(desiredVelocity));
        ValidateVector(moveGravity, nameof(moveGravity));
        if (!float.IsFinite(stepHeight) || stepHeight < 0 || !float.IsFinite(groundSnapDistance) || groundSnapDistance < 0)
            throw new ArgumentOutOfRangeException(nameof(stepHeight));
        var character = Character(characterId);
        character.MovementContacts.Clear();
        var state = character.State;
        var settings = character.Settings;
        var up = Normalize(-moveGravity);
        if (LengthSquared(up) < 1e-12f)
            up = new(0, 1, 0);
        float3 velocity;
        float3 horizontal;
        if (integrateGravity)
        {
            var currentVertical = Dot(state.Velocity, up);
            var desiredVertical = Dot(desiredVelocity, up);
            if (state.IsGrounded && desiredVertical <= 0)
                currentVertical = 0;
            else if (desiredVertical > 0)
                currentVertical = desiredVertical;
            else
                currentVertical += Dot(moveGravity, up) * deltaTime;
            horizontal = desiredVelocity - up * desiredVertical;
            velocity = horizontal + up * currentVertical;
        }
        else
        {
            velocity = desiredVelocity;
            horizontal = desiredVelocity - up * Dot(desiredVelocity, up);
        }
        var position = state.Position;
        var capsule = CreateCapsule(settings.Radius, settings.Height);
        var horizontalDelta = horizontal * deltaTime;

        var moveSettings = settings with
        {
            StepHeight = stepHeight,
            GroundSnapDistance = groundSnapDistance
        };
        if (state.IsGrounded && LengthSquared(horizontalDelta) > 1e-10f && CapsuleCast(position, settings.Radius, settings.Height, horizontalDelta, out _, default, false) && TryStep(position, horizontalDelta, moveSettings, out var stepped, out var stepHit))
        {
            position = stepped;
            state = state with
            {
                IsGrounded = true,
                GroundNormal = stepHit.Normal,
                GroundBody = stepHit.Body
            };
            velocity -= up * Dot(velocity, up);
        }
        else
        {
            var displacement = velocity * deltaTime;
            MoveAndSlide(ref position, ref velocity, displacement, moveSettings, ref capsule, character);
        }

        state = new(position, velocity, false, float3.Zero, default);
        if (TryFindGround(position, moveSettings, out var ground, out var snapDistance))
        {
            var slopeLimit = MathF.Cos(settings.MaximumSlopeAngle);
            if (Dot(ground.Normal, up) >= slopeLimit && Dot(velocity, up) <= 0)
            {
                if (snapDistance > 0)
                    position -= up * snapDistance;
                velocity -= up * Dot(velocity, up);
                state = new(position, velocity, true, ground.Normal, ground.Body);
            }
        }
        if (state.IsGrounded && state.GroundBody.Value != 0 && bodies.ContainsKey(state.GroundBody.Value))
            state = state with
            {
                GroundVelocity = FromNative(Box3DNative.b3Body_GetLinearVelocity(NativeBody(state.GroundBody)))
            };
        character.State = state;
        UpdateCharacterContacts(characterId, character);
        return state;
    }

    public void DestroyCharacter(PhysicsCharacterId3D characterId)
    {
        ThrowIfDisposed();
        if (characterId.Backend != Backend)
            throw new ArgumentException("The character ID belongs to a different 3D physics backend.", nameof(characterId));
        if (!characters.Remove(characterId, out var record))
            throw new ArgumentException("The character ID is not valid in this physics world.", nameof(characterId));
        foreach (var bodyId in record.Contacts)
            CharacterContactChanged?.Invoke(new(characterId, bodyId, PhysicsContactPhase.Exit, IsSensor(bodyId), record.State.Position, float3.Zero, 0));
    }

    public void RegisterContactBody(PhysicsBodyId3D bodyId, bool isTrigger = false)
    {
        ThrowIfDisposed();
        NativeBody(bodyId);
        if (isTrigger && !bodies[bodyId.Value].IsSensor)
            throw new ArgumentException("Create Box3D trigger bodies with a sensor shape before registering them.", nameof(bodyId));
        if (!contactBodies.TryAdd(bodyId, isTrigger))
            throw new ArgumentException($"Physics body {bodyId} is already registered for contact events.", nameof(bodyId));
    }

    public void UnregisterContactBody(PhysicsBodyId3D bodyId)
    {
        if (disposed || bodyId.Backend != Backend)
            return;
        foreach (var pair in activeContacts.Keys.Where(pair => pair.Body1 == bodyId || pair.Body2 == bodyId).ToArray())
        {
            var snapshot = activeContacts[pair];
            Dispatch(pair, PhysicsContactPhase.Exit, snapshot);
            activeContacts.Remove(pair);
        }
        contactBodies.Remove(bodyId);
    }

    private PhysicsBodyId3D CreateStaticMesh(CollisionTriangle[] triangles)
    {
        if (triangles.Length == 0)
            throw new ArgumentException("Static geometry must contain at least one triangle.", nameof(triangles));
        var vertices = new b3Vec3[checked(triangles.Length * 3)];
        var indices = new int[vertices.Length];
        for (var index = 0; index < triangles.Length; index++)
        {
            var triangle = triangles[index];
            ValidateVector(triangle.A, nameof(triangles));
            ValidateVector(triangle.B, nameof(triangles));
            ValidateVector(triangle.C, nameof(triangles));
            vertices[index * 3] = ToNative(triangle.A);
            vertices[index * 3 + 1] = ToNative(triangle.B);
            vertices[index * 3 + 2] = ToNative(triangle.C);
            indices[index * 3] = index * 3;
            indices[index * 3 + 1] = index * 3 + 1;
            indices[index * 3 + 2] = index * 3 + 2;
        }
        b3MeshData* mesh;
        fixed (b3Vec3* vertexPointer = vertices)
        fixed (int* indexPointer = indices)
        {
            var definition = new b3MeshDef
            {
                vertices = vertexPointer,
                stride = (nuint)sizeof(b3Vec3),
                indices = indexPointer,
                weldTolerance = .001f,
                vertexCount = vertices.Length,
                triangleCount = triangles.Length,
                weldVertices = 1,
                identifyEdges = 1
            };
            mesh = Box3DNative.b3CreateMesh(&definition, null, 0);
        }
        if (mesh == null)
            throw new InvalidOperationException("Box3D failed to create a static collision mesh.");
        var bodyDefinition = Box3DNative.b3DefaultBodyDef();
        bodyDefinition.type = b3BodyType.b3_staticBody;
        var body = Box3DNative.b3CreateBody(world, &bodyDefinition);
        if (Box3DNative.b3Body_IsValid(body) == 0)
        {
            Box3DNative.b3DestroyMesh(mesh);
            throw new InvalidOperationException("Box3D failed to create a static mesh body.");
        }
        try
        {
            var layer = PhysicsLayerSettings.Clamp(triangles[0].Layer);
            var shapeDefinition = CreateShapeDefinition(new(PhysicsShapeType3D.Box, new(1, 1, 1), 0, 0), layer);
            var shape = Box3DNative.b3CreateMeshShape(body, &shapeDefinition, mesh, new b3Vec3 { x = 1, y = 1, z = 1 });
            if (Box3DNative.b3Shape_IsValid(shape) == 0)
                throw new InvalidOperationException("Box3D failed to attach a static collision mesh.");
            var bodyId = PublicId(body);
            bodies.Add(bodyId.Value, new(body, shape, false, mesh, new(PhysicsShapeType3D.Box, new(1, 1, 1), 0, 0), false) { Layer = layer });
            return bodyId;
        }
        catch
        {
            Box3DNative.b3DestroyBody(body);
            Box3DNative.b3DestroyMesh(mesh);
            throw;
        }
    }

    private void MoveAndSlide(ref float3 position, ref float3 velocity, float3 displacement, PhysicsCharacterSettings3D settings, ref b3Capsule capsule, CharacterRecord character)
    {
        var remaining = displacement;
        Span<PlaneHit> planeHits = stackalloc PlaneHit[32];
        Span<b3CollisionPlane> fallbackPlanes = stackalloc b3CollisionPlane[1];
        Span<b3CollisionPlane> planes = stackalloc b3CollisionPlane[32];
        fixed (b3Capsule* capsulePointer = &capsule)
            for (var iteration = 0; iteration < 4 && LengthSquared(remaining) > 1e-10f; iteration++)
            {
                var fraction = CastCharacterMover(position, capsulePointer, remaining, default);
                if (!float.IsFinite(fraction) || fraction >= 1)
                {
                    position += remaining;
                    break;
                }
                fraction = Math.Clamp(fraction, 0, 1);
                var distance = MathF.Sqrt(LengthSquared(remaining));
                var safeFraction = Math.Max(0, fraction - settings.SkinWidth / Math.Max(distance, settings.SkinWidth));
                var contactOrigin = position + remaining * fraction;
                position += remaining * safeFraction;
                var unconsumed = remaining * (1 - safeFraction);
                var planeCount = CollectPlanes(contactOrigin, ref capsule, planeHits, default);
                if (planeCount == 0)
                {
                    if (CapsuleCast(contactOrigin, settings.Radius, settings.Height, remaining * (1 - fraction), out var hit))
                    {
                        character.MovementContacts[hit.Body] = (hit.Point, hit.Normal);
                        fallbackPlanes[0] = CreateCollisionPlane(hit.Normal, hit.Point - contactOrigin);
                        unconsumed = SolvePlanes(unconsumed, fallbackPlanes);
                        velocity = ClipVector(velocity, fallbackPlanes);
                    }
                    else
                        unconsumed = float3.Zero;
                }
                else
                {
                    for (var i = 0; i < planeCount; i++)
                    {
                        character.MovementContacts[planeHits[i].Body] = (contactOrigin + FromNative(planeHits[i].Result.point), FromNative(planeHits[i].Result.plane.normal));
                        planes[i] = new b3CollisionPlane { plane = planeHits[i].Result.plane, pushLimit = float.MaxValue, clipVelocity = 1 };
                    }
                    unconsumed = SolvePlanes(unconsumed, planes[..planeCount]);
                    velocity = ClipVector(velocity, planes[..planeCount]);
                }
                remaining = unconsumed;
            }
    }

    private bool TryStep(float3 position, float3 horizontalDelta, PhysicsCharacterSettings3D settings, out float3 stepped, out PhysicsQueryHit3D ground)
    {
        if (settings.StepHeight <= 0)
        {
            stepped = default;
            ground = default;
            return false;
        }
        var up = Up;
        var rise = up * (settings.StepHeight + settings.SkinWidth);
        if (CapsuleCast(position + up * settings.SkinWidth, settings.Radius, settings.Height, rise, out _))
        {
            stepped = default;
            ground = default;
            return false;
        }
        var raised = position + rise;
        var horizontalLength = MathF.Sqrt(LengthSquared(horizontalDelta));
        var forward = horizontalDelta / horizontalLength;
        var stepForward = forward * Math.Max(horizontalLength, settings.Radius * 1.5f);
        if (CapsuleCast(raised, settings.Radius, settings.Height, stepForward, out _))
        {
            stepped = default;
            ground = default;
            return false;
        }
        var across = raised + stepForward;
        var rayOrigin = across + up * (settings.Height * .5f);
        var rayTranslation = -up * (settings.Height + settings.StepHeight + settings.GroundSnapDistance + settings.SkinWidth);
        if (!Raycast(new(rayOrigin, rayTranslation), out ground) || Dot(ground.Normal, up) < MathF.Cos(settings.MaximumSlopeAngle))
        {
            stepped = default;
            ground = default;
            return false;
        }
        stepped = ground.Point + up * (settings.Height * .5f + settings.SkinWidth);
        var riseHeight = Dot(stepped - position, up);
        if (riseHeight < 0 || riseHeight > settings.StepHeight + settings.SkinWidth * 2)
        {
            stepped = default;
            ground = default;
            return false;
        }
        return true;
    }

    private bool TryFindGround(float3 position, PhysicsCharacterSettings3D settings, out PhysicsQueryHit3D hit, out float distance)
    {
        var up = Up;
        var rayOrigin = position - up * (settings.Height * .5f) + up * settings.SkinWidth;
        var translation = -up * (settings.GroundSnapDistance + settings.SkinWidth * 2);
        if (!Raycast(new(rayOrigin, translation), out hit))
        {
            distance = 0;
            return false;
        }
        distance = Math.Max(0, Dot(position - up * (settings.Height * .5f) - hit.Point, up));
        return distance <= settings.GroundSnapDistance + settings.SkinWidth * 2;
    }

    private int CollectPlanes(float3 origin, ref b3Capsule capsule, Span<PlaneHit> destination, PhysicsBodyId3D ignoredBody, bool includeSensors = false, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var queryIds = queryOnlyOnly ? bodies.Where(pair => pair.Value.QueryOnly).Select(pair => pair.Key).ToArray() : [];
        fixed (PlaneHit* results = destination)
        fixed (b3Capsule* capsulePointer = &capsule)
        fixed (ulong* queryPointer = queryIds)
        {
            var collector = new PlaneCollector { Results = results, Capacity = destination.Length, IgnoredBody = ignoredBody, IncludeSensors = includeSensors ? (byte)1 : (byte)0, QueryOnlyBodies = queryPointer, QueryOnlyCount = queryIds.Length, QueryOnlyOnly = queryOnlyOnly ? (byte)1 : (byte)0 };
            Box3DNative.b3World_CollideMover(world, ToNative(origin), capsulePointer, QueryFilter(layerMask), &CollectMoverPlanes, &collector);
            return collector.Count;
        }
    }

    private void DrainContacts()
    {
        var current = new Dictionary<BodyPair, ContactSnapshot>();
        var nativeEvents = Box3DNative.b3World_GetContactEvents(world);
        var hitSnapshots = new Dictionary<BodyPair, ContactSnapshot>();
        for (var index = 0; index < nativeEvents.hitCount; index++)
        {
            var contact = nativeEvents.hitEvents[index];
            if (!TryResolveBody(contact.shapeIdA, out var body1) || !TryResolveBody(contact.shapeIdB, out var body2))
                continue;
            var pair = BodyPair.Create(body1, body2);
            hitSnapshots[pair] = new(FromNative(contact.point), FromNative(contact.normal), 0, false);
        }

        foreach (var (bodyId, _) in contactBodies)
        {
            if (!bodies.TryGetValue(bodyId.Value, out var record) || Box3DNative.b3Shape_IsValid(record.Shape) == 0)
                continue;
            if (record.IsSensor)
            {
                var capacity = Box3DNative.b3Shape_GetSensorCapacity(record.Shape);
                if (capacity <= 0)
                    continue;
                var visitors = new b3ShapeId[capacity];
                int count;
                fixed (b3ShapeId* visitorPointer = visitors)
                    count = Box3DNative.b3Shape_GetSensorData(record.Shape, visitorPointer, visitors.Length);
                for (var index = 0; index < count; index++)
                    if (TryResolveBody(visitors[index], out var visitor))
                        AddContact(current, bodyId, visitor, true, default);
                continue;
            }
            var contactCapacity = Box3DNative.b3Shape_GetContactCapacity(record.Shape);
            if (contactCapacity <= 0)
                continue;
            var contacts = new b3ContactData[contactCapacity];
            int contactCount;
            fixed (b3ContactData* contactPointer = contacts)
                contactCount = Box3DNative.b3Shape_GetContactData(record.Shape, contactPointer, contacts.Length);
            for (var index = 0; index < contactCount; index++)
            {
                var contact = contacts[index];
                if (!TryResolveBody(contact.shapeIdA, out var body1) || !TryResolveBody(contact.shapeIdB, out var body2))
                    continue;
                var pair = BodyPair.Create(body1, body2);
                hitSnapshots.TryGetValue(pair, out var hit);
                AddContact(current, body1, body2, false, hit);
            }
        }

        foreach (var (pair, snapshot) in current)
            Dispatch(pair, activeContacts.ContainsKey(pair) ? PhysicsContactPhase.Stay : PhysicsContactPhase.Enter, snapshot);
        foreach (var (pair, snapshot) in activeContacts)
            if (!current.ContainsKey(pair))
                Dispatch(pair, PhysicsContactPhase.Exit, snapshot);
        activeContacts.Clear();
        foreach (var (pair, snapshot) in current)
            activeContacts.Add(pair, snapshot);
    }

    private void AddContact(Dictionary<BodyPair, ContactSnapshot> current, PhysicsBodyId3D body1, PhysicsBodyId3D body2, bool sensor, ContactSnapshot hit)
    {
        if (body1 == body2 || (!contactBodies.ContainsKey(body1) && !contactBodies.ContainsKey(body2)))
            return;
        var pair = BodyPair.Create(body1, body2);
        var isTrigger = sensor || contactBodies.GetValueOrDefault(body1) || contactBodies.GetValueOrDefault(body2) || bodies[body1.Value].IsSensor || bodies[body2.Value].IsSensor;
        var snapshot = hit.Normal != float3.Zero ? hit : ApproximateContact(body1, body2, isTrigger);
        current[pair] = snapshot with
        {
            IsTrigger = isTrigger
        };
    }

    private ContactSnapshot ApproximateContact(PhysicsBodyId3D body1, PhysicsBodyId3D body2, bool isTrigger)
    {
        var first = FromNative(Box3DNative.b3Body_GetPosition(NativeBody(body1)));
        var second = FromNative(Box3DNative.b3Body_GetPosition(NativeBody(body2)));
        var delta = second - first;
        var length = MathF.Sqrt(LengthSquared(delta));
        var normal = length > 1e-6f ? delta / length : Up;
        return new((first + second) * .5f, normal, 0, isTrigger);
    }

    private void Dispatch(BodyPair pair, PhysicsContactPhase phase, ContactSnapshot snapshot)
        => contactChanged?.Invoke(new(phase, pair.Body1, pair.Body2, snapshot.IsTrigger, snapshot.Point, snapshot.Normal, snapshot.PenetrationDepth));

    private bool TryResolveBody(b3ShapeId shape, out PhysicsBodyId3D bodyId)
    {
        if (Box3DNative.b3Shape_IsValid(shape) != 0)
        {
            var body = Box3DNative.b3Shape_GetBody(shape);
            if (Box3DNative.b3Body_IsValid(body) != 0)
            {
                var id = PublicId(body);
                if (bodies.ContainsKey(id.Value))
                {
                    bodyId = id;
                    return true;
                }
            }
        }
        bodyId = default;
        return false;
    }


    private CharacterRecord Character(PhysicsCharacterId3D id)
    {
        if (id.Backend != Backend)
            throw new ArgumentException("The character ID belongs to a different 3D physics backend.", nameof(id));
        if (!characters.TryGetValue(id, out var character))
            throw new ArgumentException("The character ID is not valid in this physics world.", nameof(id));
        return character;
    }

    private void UpdateCharacterGround(CharacterRecord character)
    {
        if (TryFindGround(character.State.Position, character.Settings, out var ground, out var distance) && Dot(ground.Normal, Up) >= MathF.Cos(character.Settings.MaximumSlopeAngle))
        {
            var position = character.State.Position - Up * distance;
            var groundVelocity = ground.Body.Value != 0 && bodies.ContainsKey(ground.Body.Value) ? FromNative(Box3DNative.b3Body_GetLinearVelocity(NativeBody(ground.Body))) : float3.Zero;
            character.State = character.State with
            {
                Position = position,
                IsGrounded = true,
                GroundBody = ground.Body,
                GroundNormal = ground.Normal,
                GroundVelocity = groundVelocity
            };
        }
    }

    private void UpdateCharacterContacts(PhysicsCharacterId3D characterId, CharacterRecord character)
    {
        var previous = characterFilter;
        characterFilter = CharacterQueryFilter(character.Settings.Layer);
        try
        {
            UpdateCharacterContactsCore(characterId, character);
        }
        finally { characterFilter = previous; }
    }

    private void UpdateCharacterContactsCore(PhysicsCharacterId3D characterId, CharacterRecord character)
    {
        var current = new HashSet<PhysicsBodyId3D>();
        current.UnionWith(character.MovementContacts.Keys);
        var settings = character.Settings;
        var capsule = CreateCapsule(settings.Radius, settings.Height);
        // Movement stops at the skin gap; contact reporting must include that same gap.
        capsule.radius += settings.SkinWidth * 2;
        Span<PlaneHit> planes = stackalloc PlaneHit[64];
        var count = CollectPlanes(character.State.Position, ref capsule, planes, default, true);
        for (var index = 0; index < count; index++)
            current.Add(planes[index].Body);

        var segment = Math.Max(0, settings.Height * .5f - settings.Radius);
        var sampleCount = Math.Max(1, (int)MathF.Ceiling(segment * 2 / settings.Radius));
        for (var sample = 0; sample <= sampleCount; sample++)
        {
            var alpha = sampleCount == 0 ? 0 : (float)sample / sampleCount;
            var sampleCenter = character.State.Position + Up * ((alpha * 2 - 1) * segment);
            foreach (var bodyId in OverlapSphere(sampleCenter, settings.Radius + settings.SkinWidth * 2, true))
                current.Add(bodyId);
        }

        foreach (var bodyId in current)
        {
            var phase = character.Contacts.Contains(bodyId) ? PhysicsContactPhase.Stay : PhysicsContactPhase.Enter;
            var bodyPosition = FromNative(Box3DNative.b3Body_GetPosition(NativeBody(bodyId)));
            var normal = Normalize(character.State.Position - bodyPosition);
            var contact = character.MovementContacts.GetValueOrDefault(bodyId, (character.State.Position, normal));
            CharacterContactChanged?.Invoke(new(characterId, bodyId, phase, IsSensor(bodyId), contact.Item1, contact.Item2, 0));
        }
        foreach (var bodyId in character.Contacts)
            if (!current.Contains(bodyId))
                CharacterContactChanged?.Invoke(new(characterId, bodyId, PhysicsContactPhase.Exit, IsSensor(bodyId), character.State.Position, float3.Zero, 0));
        character.Contacts.Clear();
        foreach (var bodyId in current)
            character.Contacts.Add(bodyId);
    }

    private b3BodyId NativeBody(PhysicsBodyId3D bodyId)
    {
        ThrowIfDisposed();
        if (bodyId.Backend != Backend)
            throw new ArgumentException("The body ID belongs to a different 3D physics backend.", nameof(bodyId));
        if (!bodies.TryGetValue(bodyId.Value, out var record) || Box3DNative.b3Body_IsValid(record.Body) == 0)
            throw new ArgumentException("The body ID is not valid in this Box3D world.", nameof(bodyId));
        return record.Body;
    }

    private void ValidateIgnoredBody(PhysicsBodyId3D bodyId)
    {
        if (bodyId.Value == 0)
            return;
        NativeBody(bodyId);
    }

    private b3ShapeDef CreateShapeDefinition(PhysicsShapeDefinition3D shape, int layer)
    {
        var definition = Box3DNative.b3DefaultShapeDef();
        // Category is the body's layer; the mask is every layer the collision matrix lets it touch.
        definition.filter.categoryBits = PhysicsLayerSettings.Bit(layer);
        definition.filter.maskBits = layerSettings.CollisionMask(layer);
        var material = Box3DNative.b3DefaultSurfaceMaterial();
        material.friction = shape.Friction;
        material.restitution = shape.Restitution;
        definition.baseMaterial = material;
        definition.density = shape.Density;
        definition.isSensor = (byte)(shape.IsSensor ? 1 : 0);
        definition.enableSensorEvents = 1;
        definition.enableContactEvents = 1;
        definition.enableHitEvents = 1;
        definition.invokeContactCreation = 1;
        definition.updateBodyMass = 1;
        return definition;
    }

    private static b3CollisionPlane CreateCollisionPlane(float3 normal, float3 point)
        => new()
        {
            plane = new b3Plane { normal = ToNative(normal), offset = Dot(normal, point) },
            pushLimit = float.MaxValue,
            clipVelocity = 1
        };

    private static b3Capsule CreateCapsule(float radius, float height)
    {
        var segment = height * .5f - radius;
        return new()
        {
            center1 = new b3Vec3 { y = -segment },
            center2 = new b3Vec3 { y = segment },
            radius = radius
        };
    }

    /// <summary>Filter for a query: the active character's mask while a character moves, otherwise the caller's layer mask.</summary>
    private b3QueryFilter QueryFilter(uint? layerMask)
        => characterFilter ?? new()
        {
            categoryBits = ulong.MaxValue,
            maskBits = layerMask ?? layerSettings.DefaultQueryMask
        };

    private b3QueryFilter CharacterQueryFilter(int layer)
        => new()
        {
            categoryBits = PhysicsLayerSettings.Bit(layer),
            maskBits = layerSettings.CollisionMask(layer)
        };

    private static float3 SolvePlanes(float3 delta, Span<b3CollisionPlane> planes)
    {
        fixed (b3CollisionPlane* pointer = planes)
            return FromNative(Box3DNative.b3SolvePlanes(ToNative(delta), pointer, planes.Length).delta);
    }

    private static float3 ClipVector(float3 vector, Span<b3CollisionPlane> planes)
    {
        fixed (b3CollisionPlane* pointer = planes)
            return FromNative(Box3DNative.b3ClipVector(ToNative(vector), pointer, planes.Length));
    }

    private static PhysicsBodyId3D PublicId(b3BodyId body) => new(PhysicsBackend3D.Box3D, Pack(body));
    private static ulong Pack(b3BodyId body) => unchecked((uint)body.index1) | ((ulong)body.world0 << 32) | ((ulong)body.generation << 48);

    private static float3 ToNative(b3Vec3 value) => new(value.x, value.y, value.z);
    private static b3Vec3 ToNative(float3 value) => new() { x = value.X, y = value.Y, z = value.Z };
    private static float3 FromNative(b3Vec3 value) => new(value.x, value.y, value.z);
    private static float3 Normalize(float3 value)
    {
        var length = MathF.Sqrt(LengthSquared(value));
        return length > 1e-6f ? value / length : float3.Zero;
    }
    private static b3Quat ToNative(floatQuat value)
    {
        var length = MathF.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z + value.W * value.W);
        if (!float.IsFinite(length) || length <= 1e-6f)
            return Box3DNative.b3Quat_identity;
        return new()
        {
            v = new b3Vec3 { x = value.X / length, y = value.Y / length, z = value.Z / length },
            s = value.W / length
        };
    }

    private static float Dot(float3 first, float3 second) => first.X * second.X + first.Y * second.Y + first.Z * second.Z;
    private static float LengthSquared(float3 value) => Dot(value, value);
    private float3 Up
    {
        get
        {
            var length = MathF.Sqrt(LengthSquared(gravity));
            return length > 1e-6f ? -gravity / length : new float3(0, 1, 0);
        }
    }

    private static void ValidateVector(float3 value, string parameterName)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ArgumentOutOfRangeException(parameterName, "Physics vectors must be finite.");
    }

    private static void ValidateDeltaTime(float deltaTime)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
    }

    private static void ValidateCapsule(float radius, float height)
    {
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(height) || height < radius * 2)
            throw new ArgumentOutOfRangeException(nameof(height), "A capsule must have positive radius and height at least twice its radius.");
    }

    private static void ValidateShape(PhysicsShapeDefinition3D shape)
    {
        if (!float.IsFinite(shape.Density) || shape.Density < 0 || !float.IsFinite(shape.Friction) || shape.Friction < 0 || !float.IsFinite(shape.Restitution) || shape.Restitution < 0)
            throw new ArgumentOutOfRangeException(nameof(shape), "Shape material values must be finite and non-negative.");
        switch (shape.Type)
        {
            case PhysicsShapeType3D.Box:
                ValidateVector(shape.HalfExtents, nameof(shape));
                if (shape.HalfExtents.X <= 0 || shape.HalfExtents.Y <= 0 || shape.HalfExtents.Z <= 0)
                    throw new ArgumentOutOfRangeException(nameof(shape), "Box half-extents must be positive.");
                break;
            case PhysicsShapeType3D.Sphere:
                if (!float.IsFinite(shape.Radius) || shape.Radius <= 0)
                    throw new ArgumentOutOfRangeException(nameof(shape), "Sphere radius must be positive.");
                break;
            case PhysicsShapeType3D.Capsule:
                ValidateCapsule(shape.Radius, shape.Height);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), "Unknown 3D shape type.");
        }
    }

    private static void ValidateCharacterSettings(PhysicsCharacterSettings3D settings)
    {
        ValidateCapsule(settings.Radius, settings.Height);
        if (!float.IsFinite(settings.StepHeight) || settings.StepHeight < 0 || !float.IsFinite(settings.MaximumSlopeAngle) || settings.MaximumSlopeAngle < 0 || settings.MaximumSlopeAngle >= MathF.PI * .5f || !float.IsFinite(settings.StairSlopeAngle) || settings.StairSlopeAngle < 0 || settings.StairSlopeAngle >= MathF.PI * .5f || !float.IsFinite(settings.GroundSnapDistance) || settings.GroundSnapDistance < 0 || !float.IsFinite(settings.SkinWidth) || settings.SkinWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "Character step, slope, snap, or skin settings are invalid.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static float RayCastCallback(b3ShapeId shape, b3Vec3 point, b3Vec3 normal, float fraction, ulong material, int triangleIndex, int childIndex, void* contextPointer)
    {
        var context = (RayCastContext*)contextPointer;
        if (Box3DNative.b3Shape_IsValid(shape) == 0)
            return -1;
        var body = Box3DNative.b3Shape_GetBody(shape);
        if (Box3DNative.b3Body_IsValid(body) == 0)
            return -1;
        var bodyId = PublicId(body);
        if (context->IgnoredBody.Value != 0 && context->IgnoredBody == bodyId || context->IncludeSensors == 0 && Box3DNative.b3Shape_IsSensor(shape) != 0 || context->QueryOnlyOnly != 0 && !Contains(context->QueryOnlyBodies, context->QueryOnlyCount, bodyId.Value))
            return context->MaxFraction;
        if (context->HasHit == 0 || fraction < context->Hit.Fraction)
        {
            context->Hit = new(bodyId, ToNative(point), ToNative(normal), fraction);
            context->MaxFraction = fraction;
            context->HasHit = 1;
        }
        return context->MaxFraction;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte CollectMoverPlanes(b3ShapeId shape, b3PlaneResult* results, int count, void* contextPointer)
    {
        var collector = (PlaneCollector*)contextPointer;
        if (Box3DNative.b3Shape_IsValid(shape) == 0)
            return 1;
        var body = Box3DNative.b3Shape_GetBody(shape);
        if (Box3DNative.b3Body_IsValid(body) == 0)
            return 1;
        var bodyId = PublicId(body);
        if (collector->IgnoredBody.Value != 0 && collector->IgnoredBody == bodyId || collector->IncludeSensors == 0 && Box3DNative.b3Shape_IsSensor(shape) != 0 || collector->QueryOnlyOnly != 0 && !Contains(collector->QueryOnlyBodies, collector->QueryOnlyCount, bodyId.Value))
            return 1;
        for (var index = 0; index < count && collector->Count < collector->Capacity; index++)
        {
            collector->Results[collector->Count++] = new PlaneHit { Result = results[index], Body = bodyId };
        }
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte OverlapCallback(b3ShapeId shape, void* contextPointer)
    {
        var collector = (OverlapCollector*)contextPointer;
        if (Box3DNative.b3Shape_IsValid(shape) == 0)
            return 1;
        var sensor = Box3DNative.b3Shape_IsSensor(shape) != 0;
        if (sensor && collector->IncludeSensors == 0)
            return 1;
        // Box3D holds its broad-phase lock during this callback. Calling another shape query here can re-enter native query state.
        // The AABB is a conservative sphere overlap, so callers may receive corner candidates and apply exact filtering if needed.
        var body = Box3DNative.b3Shape_GetBody(shape);
        if (Box3DNative.b3Body_IsValid(body) == 0)
            return 1;
        var id = PublicId(body);
        if (collector->QueryOnlyOnly != 0 && !Contains(collector->QueryOnlyBodies, collector->QueryOnlyCount, id.Value))
            return 1;
        for (var index = 0; index < collector->Count; index++)
        if (collector->Results[index] == id)
            return 1;
        if (collector->Count < collector->Capacity)
            collector->Results[collector->Count++] = id;
        return 1;
    }

    private static bool Contains(ulong* values, int count, ulong value)
    {
        for (var index = 0; index < count; index++)
        if (values[index] == value)
            return true;
        return false;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        foreach (var record in bodies.Values)
        {
            Box3DNative.b3DestroyBody(record.Body);
            if (record.Mesh != null)
                Box3DNative.b3DestroyMesh(record.Mesh);
        }
        if (Box3DNative.b3World_IsValid(world) != 0)
            Box3DNative.b3DestroyWorld(world);
        bodies.Clear();
        contactBodies.Clear();
        activeContacts.Clear();
        characters.Clear();
        contactChanged = null;
    }
}
