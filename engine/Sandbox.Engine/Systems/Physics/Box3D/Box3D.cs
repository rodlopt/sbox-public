using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sandbox;

/// <summary>
/// The C API of the public Box3D (github.com/erincatto/box3d at 804557e, single precision), as its headers have it. It's a
/// library of its own: engine2 has another Box3D inside, which <see cref="PhysicsWorld3d"/> uses.
/// </summary>
internal static unsafe class Box3D
{
	const string Library = "box3d";

	// Vector3 wraps System.Numerics', which isn't passed as three floats on every platform
	[StructLayout( LayoutKind.Sequential )]
	public struct Vec3
	{
		public float X, Y, Z;

		public static implicit operator Vec3( Vector3 v ) => new() { X = v.x, Y = v.y, Z = v.z };
		public static implicit operator Vector3( Vec3 v ) => new( v.X, v.Y, v.Z );
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Quat
	{
		public Vec3 V;
		public float S;

		public static implicit operator Quat( Rotation r )
		{
			// Box3D only takes unit rotations, and one that's never been set is all zeros
			var length = MathF.Sqrt( r.x * r.x + r.y * r.y + r.z * r.z + r.w * r.w );
			if ( !(length > 0.0001f) ) return new() { S = 1 };
			return new() { V = new Vec3 { X = r.x / length, Y = r.y / length, Z = r.z / length }, S = r.w / length };
		}

		public static implicit operator Rotation( Quat q ) => new( q.V.X, q.V.Y, q.V.Z, q.S );
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Pose
	{
		public Vec3 Position;
		public Quat Rotation;

		public static implicit operator Pose( Transform t ) => new() { Position = t.Position, Rotation = t.Rotation };
		public static implicit operator Transform( Pose p ) => new( p.Position, p.Rotation );
	}

	public enum BodyType
	{
		Static,
		Kinematic,
		Dynamic
	}

	public enum ShapeType
	{
		Capsule,
		Compound,
		HeightField,
		Hull,
		Mesh,
		Sphere
	}

	public enum JointType
	{
		Parallel,
		Distance,
		Filter,
		Motor,
		Prismatic,
		Revolute,
		Spherical,
		Weld,
		Wheel,
		Mover,
		Pogo,
		MotionLock,
		Tire
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WorldId
	{
		public ushort Index1;
		public ushort Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyId
	{
		public int Index1;
		public ushort World0;
		public ushort Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ShapeId
	{
		public int Index1;
		public ushort World0;
		public ushort Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct JointId
	{
		public int Index1;
		public ushort World0;
		public ushort Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactId
	{
		public int Index1;
		public ushort World0;
		public short Padding;
		public uint Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Bounds
	{
		public Vec3 LowerBound;
		public Vec3 UpperBound;

		public static implicit operator Bounds( BBox b ) => new() { LowerBound = b.Mins, UpperBound = b.Maxs };
		public static implicit operator BBox( Bounds b ) => new( b.LowerBound, b.UpperBound );
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Matrix3
	{
		public Vec3 Cx;
		public Vec3 Cy;
		public Vec3 Cz;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Capacity
	{
		public int StaticShapeCount;
		public int DynamicShapeCount;
		public int StaticBodyCount;
		public int DynamicBodyCount;
		public int ContactCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WorldDef
	{
		public Vec3 Gravity;
		public float RestitutionThreshold;
		public int RestitutionIterations;
		public byte EnableRestitutionPropagation;
		public float HitEventThreshold;
		public float ContactHertz;
		public float ContactDampingRatio;
		public float ContactSpeed;
		public float MaximumLinearSpeed;
		public float IsotropicInertiaTolerance;
		public nint FrictionCallback;
		public nint RestitutionCallback;
		public byte EnableSleep;
		public byte EnableContinuous;
		public uint WorkerCount;
		public nint EnqueueTask;
		public nint FinishTask;
		public nint UserTaskContext;
		public nint UserData;
		public nint CreateDebugShape;
		public nint DestroyDebugShape;
		public nint UserDebugShapeContext;
		public Capacity Capacity;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyDef
	{
		public BodyType Type;
		public Vec3 Position;
		public Quat Rotation;
		public Vec3 LinearVelocity;
		public Vec3 AngularVelocity;
		public float LinearDamping;
		public float AngularDamping;
		public float GravityScale;
		public float SleepThreshold;
		public float SafetyFactor;
		public nint Name;
		public nint UserData;
		public byte FixedRotation;
		public byte EnableSleep;
		public byte IsAwake;
		public byte IsBullet;
		public byte IsEnabled;
		public byte AllowFastRotation;
		public byte EnableContactRecycling;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Filter
	{
		public ulong CategoryBits;
		public ulong MaskBits;
		public int GroupIndex;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SurfaceMaterial
	{
		public float Friction;
		public float Restitution;
		public float RollingResistance;
		public Vec3 TangentVelocity;
		public ulong UserMaterialId;
		public uint CustomColor;
		public uint Padding;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ShapeDef
	{
		public nint Name;
		public nint UserData;
		public SurfaceMaterial* Materials;
		public int MaterialCount;
		public SurfaceMaterial BaseMaterial;
		public float Density;
		public float ExplosionScale;
		public Filter Filter;
		public byte EnableCustomFiltering;
		public byte IsSensor;
		public byte EnableSensorEvents;
		public byte EnableContactEvents;
		public byte EnableHitEvents;
		public byte EnablePreSolveEvents;
		public byte InvokeContactCreation;
		public byte UpdateBodyMass;
		public byte EnableSpeculativeContact;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct JointDef
	{
		public nint UserData;
		public BodyId BodyIdA;
		public BodyId BodyIdB;
		public Pose LocalFrameA;
		public Pose LocalFrameB;
		public float ForceThreshold;
		public float TorqueThreshold;
		public float ConstraintHertz;
		public float ConstraintDampingRatio;
		public float DrawScale;
		public byte CollideConnected;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct DistanceJointDef
	{
		public JointDef Base;
		public float Length;
		public byte EnableSpring;
		public float LowerSpringForce;
		public float UpperSpringForce;
		public float Hertz;
		public float DampingRatio;
		public byte EnableLimit;
		public float MinLength;
		public float MaxLength;
		public byte EnableMotor;
		public float MaxMotorForce;
		public float MotorSpeed;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct MotorJointDef
	{
		public JointDef Base;
		public Vec3 LinearVelocity;
		public float MaxVelocityForce;
		public Vec3 AngularVelocity;
		public float MaxVelocityTorque;
		public float LinearHertz;
		public float LinearDampingRatio;
		public float MaxSpringForce;
		public float AngularHertz;
		public float AngularDampingRatio;
		public float MaxSpringTorque;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct FilterJointDef
	{
		public JointDef Base;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ParallelJointDef
	{
		public JointDef Base;
		public float Hertz;
		public float DampingRatio;
		public float MaxTorque;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct PrismaticJointDef
	{
		public JointDef Base;
		public byte EnableSpring;
		public float Hertz;
		public float DampingRatio;
		public float TargetTranslation;
		public byte EnableLimit;
		public float LowerTranslation;
		public float UpperTranslation;
		public byte EnableMotor;
		public float MaxMotorForce;
		public float MotorSpeed;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct RevoluteJointDef
	{
		public JointDef Base;
		public float TargetAngle;
		public byte EnableSpring;
		public float Hertz;
		public float DampingRatio;
		public float MaxSpringTorque;
		public byte EnableLimit;
		public float LowerAngle;
		public float UpperAngle;
		public byte EnableMotor;
		public float MaxMotorTorque;
		public float MotorSpeed;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SphericalJointDef
	{
		public JointDef Base;
		public byte EnableSpring;
		public float Hertz;
		public float DampingRatio;
		public Quat TargetRotation;
		public byte EnableConeLimit;
		public float ConeAngle;
		public byte EnableTwistLimit;
		public float LowerTwistAngle;
		public float UpperTwistAngle;
		public byte EnableMotor;
		public float MaxMotorTorque;
		public Vec3 MotorVelocity;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WeldJointDef
	{
		public JointDef Base;
		public float LinearHertz;
		public float AngularHertz;
		public float LinearDampingRatio;
		public float AngularDampingRatio;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WheelJointDef
	{
		public JointDef Base;
		public byte EnableSuspensionSpring;
		public float SuspensionHertz;
		public float SuspensionDampingRatio;
		public byte EnableSuspensionLimit;
		public float LowerSuspensionLimit;
		public float UpperSuspensionLimit;
		public byte EnableSpinMotor;
		public float MaxSpinTorque;
		public float SpinSpeed;
		public byte EnableSteering;
		public float SteeringHertz;
		public float SteeringDampingRatio;
		public float TargetSteeringAngle;
		public float MaxSteeringTorque;
		public byte EnableSteeringLimit;
		public float LowerSteeringLimit;
		public float UpperSteeringLimit;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct MotionLockJointDef
	{
		public JointDef Base;
		public byte LockLinearX;
		public byte LockLinearY;
		public byte LockLinearZ;
		public byte LockAngularXY;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SensorTouchEvent
	{
		public ShapeId SensorShapeId;
		public ShapeId VisitorShapeId;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SensorEvents
	{
		public SensorTouchEvent* BeginEvents;
		public SensorTouchEvent* EndEvents;
		public int BeginCount;
		public int EndCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactTouchEvent
	{
		public ShapeId ShapeIdA;
		public ShapeId ShapeIdB;
		public ContactId ContactId;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactHitEvent
	{
		public ShapeId ShapeIdA;
		public ShapeId ShapeIdB;
		public ContactId ContactId;
		public Vec3 Point;
		public Vec3 Normal;
		public float ApproachSpeed;
		public Vec3 LinearVelocityA;
		public Vec3 AngularVelocityA;
		public Vec3 LinearVelocityB;
		public Vec3 AngularVelocityB;
		public ulong UserMaterialIdA;
		public ulong UserMaterialIdB;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactEvents
	{
		public ContactTouchEvent* BeginEvents;
		public ContactTouchEvent* EndEvents;
		public ContactHitEvent* HitEvents;
		public int BeginCount;
		public int EndCount;
		public int HitCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyMoveEvent
	{
		public nint UserData;
		public Pose Transform;
		public BodyId BodyId;
		public byte FellAsleep;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyEvents
	{
		public BodyMoveEvent* MoveEvents;
		public int MoveCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct JointEvent
	{
		public JointId JointId;
		public nint UserData;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct JointEvents
	{
		public JointEvent* Events;
		public int Count;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactData
	{
		public ContactId ContactId;
		public ShapeId ShapeIdA;
		public ShapeId ShapeIdB;
		public Manifold* Manifolds;
		public int ManifoldCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct QueryFilter
	{
		public ulong CategoryBits;
		public ulong MaskBits;
		public ulong Id;
		public nint Name;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ShapeProxy
	{
		public Vec3* Points;
		public int Count;
		public float Radius;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct TreeStats
	{
		public int NodeVisits;
		public int LeafVisits;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WorldCastOutput
	{
		public Vec3 Normal;
		public Vec3 Point;
		public float Fraction;
		public int Iterations;
		public int TriangleIndex;
		public int ChildIndex;
		public int MaterialIndex;
		public byte Hit;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct MassData
	{
		public float Mass;
		public Vec3 Center;
		public Matrix3 Inertia;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Sphere
	{
		public Vec3 Center;
		public float Radius;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Capsule
	{
		public Vec3 Center1;
		public Vec3 Center2;
		public float Radius;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct HullData
	{
		public ulong Version;
		public ulong Hash;
		public Bounds Aabb;
		public float SurfaceArea;
		public float Volume;
		public float InnerRadius;
		public Vec3 Center;
		public Matrix3 CentralInertia;
		public int VertexCount;
		public int VertexOffset;
		public int PointOffset;
		public int EdgeCount;
		public int EdgeOffset;
		public int FaceCount;
		public int PlaneOffset;
		public int FaceOffset;
		public int SoaVertexOffset;
		public int SoaNormalOffset;
		public int EdgeCosineOffset;
		public int ByteCount;
		public int Padding;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct HullHalfEdge
	{
		public byte Next;
		public byte Twin;
		public byte Origin;
		public byte Face;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct MeshDef
	{
		public Vec3* Vertices;
		public nuint Stride;
		public int* Indices;
		public byte* MaterialIndices;
		public float WeldTolerance;
		public int VertexCount;
		public int TriangleCount;
		public byte WeldVertices;
		public byte UseMedianSplit;
		public byte IdentifyEdges;
		public byte ClockWiseWinding;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct MeshData
	{
		public ulong Version;
		public ulong Hash;
		public int ByteCount;
		public Bounds Bounds;
		public float SurfaceArea;
		public int TreeHeight;
		public int DegenerateCount;
		public int NodeOffset;
		public int NodeCount;
		public int VertexOffset;
		public int VertexCount;
		public int TriangleOffset;
		public int TriangleCount;
		public int MaterialOffset;
		public int MaterialCount;
		public int FlagsOffset;
		public int EdgeAngleOffset;
		public int VertexFlagOffset;
		public int VertexRingOffset;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Mesh
	{
		public MeshData* Data;
		public Vec3 Scale;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct HeightFieldDef
	{
		public float* Heights;
		public byte* MaterialIndices;
		public Vec3 Scale;
		public int CountX;
		public int CountZ;
		public float GlobalMinimumHeight;
		public float GlobalMaximumHeight;
		public byte ClockwiseWinding;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct HeightFieldData
	{
		public ulong Version;
		public ulong Hash;
		public int ByteCount;
		public Bounds Aabb;
		public float MinHeight;
		public float MaxHeight;
		public float HeightScale;
		public Vec3 Scale;
		public int ColumnCount;
		public int RowCount;
		public int HeightsOffset;
		public int MaterialOffset;
		public int FlagsOffset;
		public int VertexFlagOffset;
		public byte Clockwise;
		public fixed byte Padding[3];
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct LocalManifoldPoint
	{
		public Vec3 Point;
		public float Separation;
		public uint Pair;
		public int TriangleIndex;
		public byte TriangleFeature;
		public byte MeshFlags;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct LocalManifold
	{
		public Vec3 Normal;
		public Vec3 TriangleNormal;
		public LocalManifoldPoint* Points;
		public int PointCount;
		public int TriangleIndex;
		public int Feature;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SimplexCache
	{
		public float Metric;
		public ushort Count;
		public fixed byte IndexA[4];
		public fixed byte IndexB[4];
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct DistanceInput
	{
		public ShapeProxy ProxyA;
		public ShapeProxy ProxyB;
		public Pose Transform;
		public byte UseRadii;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct DistanceOutput
	{
		public Vec3 PointA;
		public Vec3 PointB;
		public Vec3 Normal;
		public float Distance;
		public int Iterations;
		public int SimplexCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ManifoldPoint
	{
		public Vec3 AnchorA;
		public Vec3 AnchorB;
		public float Separation;
		public float NormalImpulse;
		public float TotalNormalImpulse;
		public float NormalVelocity;
		public float BaseSeparation;
		public uint FeatureId;
		public int TriangleIndex;
		public byte Persisted;
		public byte TriangleFeature;
		public byte MeshFlags;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Manifold
	{
		public ManifoldPoints Points;
		public Vec3 Normal;
		public float TwistImpulse;
		public Vec3 FrictionImpulse;
		public Vec3 RollingImpulse;
		public int PointCount;
	}

	[InlineArray( 4 )]
	public struct ManifoldPoints
	{
		ManifoldPoint first;
	}

	[DllImport( Library )] public static extern void b3SetLengthUnitsPerMeter( float lengthUnits );
	[DllImport( Library )] public static extern WorldDef b3DefaultWorldDef();
	[DllImport( Library )] public static extern BodyDef b3DefaultBodyDef();
	[DllImport( Library )] public static extern ShapeDef b3DefaultShapeDef();
	[DllImport( Library )] public static extern QueryFilter b3DefaultQueryFilter();
	[DllImport( Library )] public static extern WorldId b3CreateWorld( WorldDef* def );
	[DllImport( Library )] public static extern void b3DestroyWorld( WorldId world );
	[DllImport( Library )] public static extern byte b3World_IsValid( WorldId id );
	[DllImport( Library )] public static extern void b3World_Step( WorldId world, float timeStep, int subStepCount );
	[DllImport( Library )] public static extern BodyEvents b3World_GetBodyEvents( WorldId world );
	[DllImport( Library )] public static extern SensorEvents b3World_GetSensorEvents( WorldId world );
	[DllImport( Library )] public static extern ContactEvents b3World_GetContactEvents( WorldId world );
	[DllImport( Library )] public static extern JointEvents b3World_GetJointEvents( WorldId world );
	[DllImport( Library )] public static extern TreeStats b3World_OverlapAABB( WorldId world, Bounds aabb, QueryFilter filter, nint fcn, nint context );
	[DllImport( Library )] public static extern TreeStats b3World_OverlapShape( WorldId world, Vec3 origin, ShapeProxy* proxy, QueryFilter filter, nint fcn, nint context );
	[DllImport( Library )] public static extern TreeStats b3World_CastRay( WorldId world, Vec3 origin, Vec3 translation, QueryFilter filter, nint fcn, nint context );
	[DllImport( Library )] public static extern TreeStats b3World_CastShape( WorldId world, Vec3 origin, ShapeProxy* proxy, Vec3 translation, QueryFilter filter, nint fcn, nint context );
	[DllImport( Library )] public static extern void b3World_EnableSleeping( WorldId world, byte flag );
	[DllImport( Library )] public static extern byte b3World_IsSleepingEnabled( WorldId world );
	[DllImport( Library )] public static extern void b3World_EnableContinuous( WorldId world, byte flag );
	[DllImport( Library )] public static extern byte b3World_IsContinuousEnabled( WorldId world );
	[DllImport( Library )] public static extern void b3World_SetCustomFilterCallback( WorldId world, nint fcn, nint context );
	[DllImport( Library )] public static extern void b3World_SetGravity( WorldId world, Vec3 gravity );
	[DllImport( Library )] public static extern void b3World_SetMaximumLinearSpeed( WorldId world, float maximumLinearSpeed );
	[DllImport( Library )] public static extern BodyId b3CreateBody( WorldId world, BodyDef* def );
	[DllImport( Library )] public static extern void b3DestroyBody( BodyId body );
	[DllImport( Library )] public static extern byte b3Body_IsValid( BodyId id );
	[DllImport( Library )] public static extern BodyType b3Body_GetType( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetType( BodyId body, BodyType type );
	[DllImport( Library )] public static extern Vec3 b3Body_GetPosition( BodyId body );
	[DllImport( Library )] public static extern Quat b3Body_GetRotation( BodyId body );
	[DllImport( Library )] public static extern Pose b3Body_GetTransform( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetTransform( BodyId body, Vec3 position, Quat rotation );
	[DllImport( Library )] public static extern Vec3 b3Body_GetLinearVelocity( BodyId body );
	[DllImport( Library )] public static extern Vec3 b3Body_GetAngularVelocity( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetLinearVelocity( BodyId body, Vec3 linearVelocity );
	[DllImport( Library )] public static extern void b3Body_SetAngularVelocity( BodyId body, Vec3 angularVelocity );
	[DllImport( Library )] public static extern void b3Body_SetTargetTransform( BodyId body, Pose target, float timeStep, byte wake );
	[DllImport( Library )] public static extern Vec3 b3Body_GetWorldPointVelocity( BodyId body, Vec3 worldPoint );
	[DllImport( Library )] public static extern void b3Body_ApplyForce( BodyId body, Vec3 force, Vec3 point, byte wake );
	[DllImport( Library )] public static extern void b3Body_ApplyForceToCenter( BodyId body, Vec3 force, byte wake );
	[DllImport( Library )] public static extern void b3Body_ApplyTorque( BodyId body, Vec3 torque, byte wake );
	[DllImport( Library )] public static extern void b3Body_ApplyLinearImpulse( BodyId body, Vec3 impulse, Vec3 point, byte wake );
	[DllImport( Library )] public static extern void b3Body_ApplyLinearImpulseToCenter( BodyId body, Vec3 impulse, byte wake );
	[DllImport( Library )] public static extern void b3Body_ApplyAngularImpulse( BodyId body, Vec3 impulse, byte wake );
	[DllImport( Library )] public static extern float b3Body_GetMass( BodyId body );
	[DllImport( Library )] public static extern Vec3 b3Body_GetLocalCenter( BodyId body );
	[DllImport( Library )] public static extern Vec3 b3Body_GetWorldCenter( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetMassData( BodyId body, MassData massData );
	[DllImport( Library )] public static extern MassData b3Body_GetMassData( BodyId body );
	[DllImport( Library )] public static extern void b3Body_ApplyMassFromShapes( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetLinearDamping( BodyId body, float linearDamping );
	[DllImport( Library )] public static extern float b3Body_GetLinearDamping( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetAngularDamping( BodyId body, float angularDamping );
	[DllImport( Library )] public static extern float b3Body_GetAngularDamping( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetGravityScale( BodyId body, float gravityScale );
	[DllImport( Library )] public static extern float b3Body_GetGravityScale( BodyId body );
	[DllImport( Library )] public static extern byte b3Body_IsAwake( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetAwake( BodyId body, byte awake );
	[DllImport( Library )] public static extern void b3Body_EnableSleep( BodyId body, byte enableSleep );
	[DllImport( Library )] public static extern void b3Body_SetSleepThreshold( BodyId body, float sleepThreshold );
	[DllImport( Library )] public static extern float b3Body_GetSleepThreshold( BodyId body );
	[DllImport( Library )] public static extern byte b3Body_IsEnabled( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetFixedRotation( BodyId body, byte flag );
	[DllImport( Library )] public static extern void b3Body_SetMotionLocks( BodyId body, uint locks );
	[DllImport( Library )] public static extern byte b3Shape_AreContactEventsEnabled( ShapeId shape );
	[DllImport( Library )] public static extern void b3Body_Disable( BodyId body );
	[DllImport( Library )] public static extern void b3Body_Enable( BodyId body );
	[DllImport( Library )] public static extern void b3Body_SetBullet( BodyId body, byte flag );
	[DllImport( Library )] public static extern void b3Body_EnableContactRecycling( BodyId body, byte flag );
	[DllImport( Library )] public static extern int b3Body_GetContactCapacity( BodyId body );
	[DllImport( Library )] public static extern int b3Body_GetContactData( BodyId body, ContactData* contactData, int capacity );
	[DllImport( Library )] public static extern int b3Body_GetJointCount( BodyId body );
	[DllImport( Library )] public static extern int b3Body_GetJoints( BodyId body, JointId* jointArray, int capacity );
	[DllImport( Library )] public static extern ShapeId b3CreateSphereShape( BodyId body, ShapeDef* def, Sphere* sphere );
	[DllImport( Library )] public static extern ShapeId b3CreateCapsuleShape( BodyId body, ShapeDef* def, Capsule* capsule );
	[DllImport( Library )] public static extern ShapeId b3CreateHullShape( BodyId body, ShapeDef* def, HullData* hull );
	[DllImport( Library )] public static extern ShapeId b3CreateMeshShape( BodyId body, ShapeDef* def, MeshData* mesh, Vec3 scale );
	[DllImport( Library )] public static extern ShapeId b3CreateHeightFieldShape( BodyId body, ShapeDef* def, HeightFieldData* heightField );
	[DllImport( Library )] public static extern void b3DestroyShape( ShapeId shape, byte updateBodyMass );
	[DllImport( Library )] public static extern byte b3Shape_IsValid( ShapeId id );
	[DllImport( Library )] public static extern ShapeType b3Shape_GetType( ShapeId shape );
	[DllImport( Library )] public static extern BodyId b3Shape_GetBody( ShapeId shape );
	[DllImport( Library )] public static extern byte b3Shape_IsSensor( ShapeId shape );
	[DllImport( Library )] public static extern nint b3Shape_GetUserData( ShapeId shape );
	[DllImport( Library )] public static extern void b3Shape_SetUserData( ShapeId shape, nint userData );
	[DllImport( Library )] public static extern void b3Shape_SetDensity( ShapeId shape, float density, byte updateBodyMass );
	[DllImport( Library )] public static extern SurfaceMaterial b3Shape_GetSurfaceMaterial( ShapeId shape );
	[DllImport( Library )] public static extern void b3Shape_SetSurfaceMaterial( ShapeId shape, SurfaceMaterial surfaceMaterial );
	[DllImport( Library )] public static extern int b3Shape_GetMeshMaterialCount( ShapeId shape );
	[DllImport( Library )] public static extern void b3Shape_SetMeshMaterial( ShapeId shape, SurfaceMaterial surfaceMaterial, int index );
	[DllImport( Library )] public static extern Filter b3Shape_GetFilter( ShapeId shape );
	[DllImport( Library )] public static extern void b3Shape_SetFilter( ShapeId shape, Filter filter, byte invokeContacts );
	[DllImport( Library )] public static extern void b3Shape_EnableSensorEvents( ShapeId shape, byte flag );
	[DllImport( Library )] public static extern void b3Shape_EnableContactEvents( ShapeId shape, byte flag );
	[DllImport( Library )] public static extern void b3Shape_EnableHitEvents( ShapeId shape, byte flag );
	[DllImport( Library )] public static extern Sphere b3Shape_GetSphere( ShapeId shape );
	[DllImport( Library )] public static extern Capsule b3Shape_GetCapsule( ShapeId shape );
	[DllImport( Library )] public static extern void b3Shape_SetSphere( ShapeId shape, Sphere* sphere );
	[DllImport( Library )] public static extern void b3Shape_SetCapsule( ShapeId shape, Capsule* capsule );
	[DllImport( Library )] public static extern void b3Shape_SetHull( ShapeId shape, HullData* hull );
	[DllImport( Library )] public static extern void b3Shape_SetMesh( ShapeId shape, MeshData* meshData, Vec3 scale );
	[DllImport( Library )] public static extern Bounds b3Shape_GetAABB( ShapeId shape );
	[DllImport( Library )] public static extern Vec3 b3Shape_GetClosestPoint( ShapeId shape, Vec3 target );
	[DllImport( Library )] public static extern MassData b3Shape_ComputeMassData( ShapeId shape );
	[DllImport( Library )] public static extern int b3Shape_GetSensorCapacity( ShapeId shape );
	[DllImport( Library )] public static extern int b3Shape_GetSensorData( ShapeId shape, ShapeId* visitorIds, int capacity );
	[DllImport( Library )] public static extern WorldCastOutput b3Shape_RayCast( ShapeId shape, Vec3 origin, Vec3 translation );
	[DllImport( Library )] public static extern void b3Shape_ApplyBuoyancy( ShapeId shape, Vec3 waterNormal, Vec3 waterPosition, float density, Vec3 waterVelocity, float linearDrag, float angularDrag, byte wake );
	[DllImport( Library )] public static extern byte b3Contact_IsValid( ContactId id );
	[DllImport( Library )] public static extern ContactData b3Contact_GetData( ContactId contact );
	[DllImport( Library )] public static extern HullData* b3CreateHull( Vec3* points, int pointCount, int maxVertexCount );
	[DllImport( Library )] public static extern HullData* b3CloneAndTransformHull( HullData* original, Pose transform, Vec3 scale );
	[DllImport( Library )] public static extern void b3DestroyHull( HullData* hull );
	[DllImport( Library )] public static extern MeshData* b3CreateMesh( MeshDef* def, int* degenerateTriangleIndices, int degenerateCapacity );
	[DllImport( Library )] public static extern void b3DestroyMesh( MeshData* mesh );
	[DllImport( Library )] public static extern HeightFieldData* b3CreateHeightField( HeightFieldDef* data );
	[DllImport( Library )] public static extern void b3DestroyHeightField( HeightFieldData* heightField );
	[DllImport( Library )] public static extern DistanceOutput b3ShapeDistance( DistanceInput* input, SimplexCache* cache, nint simplexes, int simplexCapacity );
	[DllImport( Library )] public static extern void b3CollideSpheres( LocalManifold* manifold, int capacity, Sphere* sphereA, Sphere* sphereB, Pose transformBtoA );
	[DllImport( Library )] public static extern void b3CollideCapsuleAndSphere( LocalManifold* manifold, int capacity, Capsule* capsuleA, Sphere* sphereB, Pose transformBtoA );
	[DllImport( Library )] public static extern void b3CollideHullAndSphere( LocalManifold* manifold, int capacity, HullData* hullA, Sphere* sphereB, Pose transformBtoA, nint cache );
	[DllImport( Library )] public static extern void b3CollideCapsules( LocalManifold* manifold, int capacity, Capsule* capsuleA, Capsule* capsuleB, Pose transformBtoA );
	[DllImport( Library )] public static extern void b3CollideHullAndCapsule( LocalManifold* manifold, int capacity, HullData* hullA, Capsule* capsuleB, Pose transformBtoA, nint cache );
	[DllImport( Library )] public static extern void b3CollideHulls( LocalManifold* manifold, int capacity, HullData* hullA, HullData* hullB, Pose transformBtoA, nint cache );
	[DllImport( Library )] public static extern void b3QueryMesh( Mesh* mesh, Bounds bounds, nint fcn, nint context );
	[DllImport( Library )] public static extern void b3QueryHeightField( HeightFieldData* heightField, Bounds bounds, nint fcn, nint context );
	[DllImport( Library )] public static extern Bounds b3ComputeSphereAABB( Sphere* shape, Pose transform );
	[DllImport( Library )] public static extern Bounds b3ComputeCapsuleAABB( Capsule* shape, Pose transform );
	[DllImport( Library )] public static extern Bounds b3ComputeHullAABB( HullData* shape, Pose transform );
	[DllImport( Library )] public static extern Bounds b3ComputeMeshAABB( MeshData* shape, Pose transform, Vec3 scale );
	[DllImport( Library )] public static extern Bounds b3ComputeHeightFieldAABB( HeightFieldData* shape, Pose transform );
	[DllImport( Library )] public static extern byte b3OverlapCapsule( Capsule* shape, Pose shapeTransform, ShapeProxy* proxy );
	[DllImport( Library )] public static extern byte b3OverlapHeightField( HeightFieldData* shape, Pose shapeTransform, ShapeProxy* proxy );
	[DllImport( Library )] public static extern byte b3OverlapHull( HullData* shape, Pose shapeTransform, ShapeProxy* proxy );
	[DllImport( Library )] public static extern byte b3OverlapMesh( Mesh* shape, Pose shapeTransform, ShapeProxy* proxy );
	[DllImport( Library )] public static extern byte b3OverlapSphere( Sphere* shape, Pose shapeTransform, ShapeProxy* proxy );
	[DllImport( Library )] public static extern void b3DestroyJoint( JointId joint, byte wakeAttached );
	[DllImport( Library )] public static extern byte b3Joint_IsValid( JointId id );
	[DllImport( Library )] public static extern JointType b3Joint_GetType( JointId joint );
	[DllImport( Library )] public static extern BodyId b3Joint_GetBodyA( JointId joint );
	[DllImport( Library )] public static extern BodyId b3Joint_GetBodyB( JointId joint );
	[DllImport( Library )] public static extern WorldId b3Joint_GetWorld( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetLocalFrameA( JointId joint, Pose localFrame );
	[DllImport( Library )] public static extern Pose b3Joint_GetLocalFrameA( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetLocalFrameB( JointId joint, Pose localFrame );
	[DllImport( Library )] public static extern Pose b3Joint_GetLocalFrameB( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetCollideConnected( JointId joint, byte shouldCollide );
	[DllImport( Library )] public static extern byte b3Joint_GetCollideConnected( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetUserData( JointId joint, nint userData );
	[DllImport( Library )] public static extern nint b3Joint_GetUserData( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_WakeBodies( JointId joint );
	[DllImport( Library )] public static extern byte b3Joint_IsAwake( JointId joint );
	[DllImport( Library )] public static extern Vec3 b3Joint_GetConstraintForce( JointId joint );
	[DllImport( Library )] public static extern Vec3 b3Joint_GetConstraintTorque( JointId joint );
	[DllImport( Library )] public static extern float b3Joint_GetLinearSeparation( JointId joint );
	[DllImport( Library )] public static extern float b3Joint_GetAngularSeparation( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetConstraintTuning( JointId joint, float hertz, float dampingRatio );
	[DllImport( Library )] public static extern void b3Joint_GetConstraintTuning( JointId joint, float* hertz, float* dampingRatio );
	[DllImport( Library )] public static extern void b3Joint_SetForceThreshold( JointId joint, float threshold );
	[DllImport( Library )] public static extern float b3Joint_GetForceThreshold( JointId joint );
	[DllImport( Library )] public static extern void b3Joint_SetTorqueThreshold( JointId joint, float threshold );
	[DllImport( Library )] public static extern float b3Joint_GetTorqueThreshold( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateParallelJoint( WorldId world, ParallelJointDef* def );
	[DllImport( Library )] public static extern void b3ParallelJoint_SetSpringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern void b3ParallelJoint_SetSpringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3ParallelJoint_GetSpringHertz( JointId joint );
	[DllImport( Library )] public static extern float b3ParallelJoint_GetSpringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3ParallelJoint_SetMaxTorque( JointId joint, float force );
	[DllImport( Library )] public static extern float b3ParallelJoint_GetMaxTorque( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateMotionLockJoint( WorldId world, MotionLockJointDef* def );
	[DllImport( Library )] public static extern void b3MotionLockJoint_EnableLinearLock( JointId joint, int axis, byte flag );
	[DllImport( Library )] public static extern byte b3MotionLockJoint_IsLinearLockEnabled( JointId joint, int axis );
	[DllImport( Library )] public static extern void b3MotionLockJoint_EnableAngularLock( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3MotionLockJoint_IsAngularLockEnabled( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateDistanceJoint( WorldId world, DistanceJointDef* def );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetLength( JointId joint, float length );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetLength( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_EnableSpring( JointId joint, byte enableSpring );
	[DllImport( Library )] public static extern byte b3DistanceJoint_IsSpringEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetSpringForceRange( JointId joint, float lowerForce, float upperForce );
	[DllImport( Library )] public static extern void b3DistanceJoint_GetSpringForceRange( JointId joint, float* lowerForce, float* upperForce );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetSpringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetSpringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetSpringHertz( JointId joint );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetSpringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_EnableLimit( JointId joint, byte enableLimit );
	[DllImport( Library )] public static extern byte b3DistanceJoint_IsLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetLengthRange( JointId joint, float minLength, float maxLength );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetMinLength( JointId joint );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetMaxLength( JointId joint );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetCurrentLength( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_EnableMotor( JointId joint, byte enableMotor );
	[DllImport( Library )] public static extern byte b3DistanceJoint_IsMotorEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetMotorSpeed( JointId joint, float motorSpeed );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetMotorSpeed( JointId joint );
	[DllImport( Library )] public static extern void b3DistanceJoint_SetMaxMotorForce( JointId joint, float force );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetMaxMotorForce( JointId joint );
	[DllImport( Library )] public static extern float b3DistanceJoint_GetMotorForce( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateMotorJoint( WorldId world, MotorJointDef* def );
	[DllImport( Library )] public static extern void b3MotorJoint_SetLinearVelocity( JointId joint, Vec3 velocity );
	[DllImport( Library )] public static extern Vec3 b3MotorJoint_GetLinearVelocity( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetAngularVelocity( JointId joint, Vec3 velocity );
	[DllImport( Library )] public static extern Vec3 b3MotorJoint_GetAngularVelocity( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetMaxVelocityForce( JointId joint, float maxForce );
	[DllImport( Library )] public static extern float b3MotorJoint_GetMaxVelocityForce( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetMaxVelocityTorque( JointId joint, float maxTorque );
	[DllImport( Library )] public static extern float b3MotorJoint_GetMaxVelocityTorque( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetLinearHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3MotorJoint_GetLinearHertz( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetLinearDampingRatio( JointId joint, float damping );
	[DllImport( Library )] public static extern float b3MotorJoint_GetLinearDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetAngularHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3MotorJoint_GetAngularHertz( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetAngularDampingRatio( JointId joint, float damping );
	[DllImport( Library )] public static extern float b3MotorJoint_GetAngularDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetMaxSpringForce( JointId joint, float maxForce );
	[DllImport( Library )] public static extern float b3MotorJoint_GetMaxSpringForce( JointId joint );
	[DllImport( Library )] public static extern void b3MotorJoint_SetMaxSpringTorque( JointId joint, float maxTorque );
	[DllImport( Library )] public static extern float b3MotorJoint_GetMaxSpringTorque( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateFilterJoint( WorldId world, FilterJointDef* def );
	[DllImport( Library )] public static extern JointId b3CreatePrismaticJoint( WorldId world, PrismaticJointDef* def );
	[DllImport( Library )] public static extern void b3PrismaticJoint_EnableSpring( JointId joint, byte enableSpring );
	[DllImport( Library )] public static extern byte b3PrismaticJoint_IsSpringEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetSpringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetSpringHertz( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetSpringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetSpringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetTargetTranslation( JointId joint, float targetTranslation );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetTargetTranslation( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_EnableLimit( JointId joint, byte enableLimit );
	[DllImport( Library )] public static extern byte b3PrismaticJoint_IsLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetLowerLimit( JointId joint );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetUpperLimit( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetLimits( JointId joint, float lower, float upper );
	[DllImport( Library )] public static extern void b3PrismaticJoint_EnableMotor( JointId joint, byte enableMotor );
	[DllImport( Library )] public static extern byte b3PrismaticJoint_IsMotorEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetMotorSpeed( JointId joint, float motorSpeed );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetMotorSpeed( JointId joint );
	[DllImport( Library )] public static extern void b3PrismaticJoint_SetMaxMotorForce( JointId joint, float force );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetMaxMotorForce( JointId joint );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetMotorForce( JointId joint );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetTranslation( JointId joint );
	[DllImport( Library )] public static extern float b3PrismaticJoint_GetSpeed( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateRevoluteJoint( WorldId world, RevoluteJointDef* def );
	[DllImport( Library )] public static extern void b3RevoluteJoint_EnableSpring( JointId joint, byte enableSpring );
	[DllImport( Library )] public static extern byte b3RevoluteJoint_IsSpringEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetSpringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetSpringHertz( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetSpringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetSpringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetMaxSpringTorque( JointId joint, float torque );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetMaxSpringTorque( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetTargetAngle( JointId joint, float targetRadians );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetTargetAngle( JointId joint );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetAngle( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_EnableLimit( JointId joint, byte enableLimit );
	[DllImport( Library )] public static extern byte b3RevoluteJoint_IsLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetLowerLimit( JointId joint );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetUpperLimit( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetLimits( JointId joint, float lowerLimitRadians, float upperLimitRadians );
	[DllImport( Library )] public static extern void b3RevoluteJoint_EnableMotor( JointId joint, byte enableMotor );
	[DllImport( Library )] public static extern byte b3RevoluteJoint_IsMotorEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetMotorSpeed( JointId joint, float motorSpeed );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetMotorSpeed( JointId joint );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetMotorTorque( JointId joint );
	[DllImport( Library )] public static extern void b3RevoluteJoint_SetMaxMotorTorque( JointId joint, float torque );
	[DllImport( Library )] public static extern float b3RevoluteJoint_GetMaxMotorTorque( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateSphericalJoint( WorldId world, SphericalJointDef* def );
	[DllImport( Library )] public static extern void b3SphericalJoint_EnableConeLimit( JointId joint, byte enableLimit );
	[DllImport( Library )] public static extern byte b3SphericalJoint_IsConeLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetConeLimit( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetConeLimit( JointId joint, float angleRadians );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetConeAngle( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_EnableTwistLimit( JointId joint, byte enableLimit );
	[DllImport( Library )] public static extern byte b3SphericalJoint_IsTwistLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetLowerTwistLimit( JointId joint );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetUpperTwistLimit( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetTwistLimits( JointId joint, float lowerLimitRadians, float upperLimitRadians );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetTwistAngle( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_EnableSpring( JointId joint, byte enableSpring );
	[DllImport( Library )] public static extern byte b3SphericalJoint_IsSpringEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetSpringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetSpringHertz( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetSpringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetSpringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetTargetRotation( JointId joint, Quat targetRotation );
	[DllImport( Library )] public static extern Quat b3SphericalJoint_GetTargetRotation( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_EnableMotor( JointId joint, byte enableMotor );
	[DllImport( Library )] public static extern byte b3SphericalJoint_IsMotorEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetMotorVelocity( JointId joint, Vec3 motorVelocity );
	[DllImport( Library )] public static extern Vec3 b3SphericalJoint_GetMotorVelocity( JointId joint );
	[DllImport( Library )] public static extern Vec3 b3SphericalJoint_GetMotorTorque( JointId joint );
	[DllImport( Library )] public static extern void b3SphericalJoint_SetMaxMotorTorque( JointId joint, float torque );
	[DllImport( Library )] public static extern float b3SphericalJoint_GetMaxMotorTorque( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateWeldJoint( WorldId world, WeldJointDef* def );
	[DllImport( Library )] public static extern void b3WeldJoint_SetLinearHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3WeldJoint_GetLinearHertz( JointId joint );
	[DllImport( Library )] public static extern void b3WeldJoint_SetLinearDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3WeldJoint_GetLinearDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3WeldJoint_SetAngularHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3WeldJoint_GetAngularHertz( JointId joint );
	[DllImport( Library )] public static extern void b3WeldJoint_SetAngularDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3WeldJoint_GetAngularDampingRatio( JointId joint );
	[DllImport( Library )] public static extern JointId b3CreateWheelJoint( WorldId world, WheelJointDef* def );
	[DllImport( Library )] public static extern void b3WheelJoint_EnableSuspension( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3WheelJoint_IsSuspensionEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSuspensionHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSuspensionHertz( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSuspensionDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSuspensionDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_EnableSuspensionLimit( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3WheelJoint_IsSuspensionLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetLowerSuspensionLimit( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetUpperSuspensionLimit( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSuspensionLimits( JointId joint, float lower, float upper );
	[DllImport( Library )] public static extern void b3WheelJoint_EnableSpinMotor( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3WheelJoint_IsSpinMotorEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSpinMotorSpeed( JointId joint, float speed );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSpinMotorSpeed( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetMaxSpinTorque( JointId joint, float torque );
	[DllImport( Library )] public static extern float b3WheelJoint_GetMaxSpinTorque( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSpinSpeed( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSpinTorque( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_EnableSteering( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3WheelJoint_IsSteeringEnabled( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSteeringHertz( JointId joint, float hertz );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSteeringHertz( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSteeringDampingRatio( JointId joint, float dampingRatio );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSteeringDampingRatio( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetMaxSteeringTorque( JointId joint, float torque );
	[DllImport( Library )] public static extern float b3WheelJoint_GetMaxSteeringTorque( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_EnableSteeringLimit( JointId joint, byte flag );
	[DllImport( Library )] public static extern byte b3WheelJoint_IsSteeringLimitEnabled( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetLowerSteeringLimit( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetUpperSteeringLimit( JointId joint );
	[DllImport( Library )] public static extern void b3WheelJoint_SetSteeringLimits( JointId joint, float lowerRadians, float upperRadians );
	[DllImport( Library )] public static extern void b3WheelJoint_SetTargetSteeringAngle( JointId joint, float radians );
	[DllImport( Library )] public static extern float b3WheelJoint_GetTargetSteeringAngle( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSteeringAngle( JointId joint );
	[DllImport( Library )] public static extern float b3WheelJoint_GetSteeringTorque( JointId joint );
	[DllImport( Library )] public static extern DistanceJointDef b3DefaultDistanceJointDef();
	[DllImport( Library )] public static extern MotorJointDef b3DefaultMotorJointDef();
	[DllImport( Library )] public static extern FilterJointDef b3DefaultFilterJointDef();
	[DllImport( Library )] public static extern ParallelJointDef b3DefaultParallelJointDef();
	[DllImport( Library )] public static extern MotionLockJointDef b3DefaultMotionLockJointDef();
	[DllImport( Library )] public static extern PrismaticJointDef b3DefaultPrismaticJointDef();
	[DllImport( Library )] public static extern RevoluteJointDef b3DefaultRevoluteJointDef();
	[DllImport( Library )] public static extern SphericalJointDef b3DefaultSphericalJointDef();
	[DllImport( Library )] public static extern WeldJointDef b3DefaultWeldJointDef();
	[DllImport( Library )] public static extern WheelJointDef b3DefaultWheelJointDef();
}
