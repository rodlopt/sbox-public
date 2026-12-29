using System.Runtime.InteropServices;

namespace BorealisAndroid;

/// <summary>
/// The part of Box3D's C API the test uses (box3d.h at 804557e, single precision). s&amp;box's own physics is a Box3D inside
/// engine2; this is the public one, built as a library of its own.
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

		public static implicit operator Quat( Rotation r ) => new() { V = new Vec3 { X = r.x, Y = r.y, Z = r.z }, S = r.w };
		public static implicit operator Rotation( Quat q ) => new( q.V.X, q.V.Y, q.V.Z, q.S );
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Pose
	{
		public Vec3 Position;
		public Quat Rotation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WorldId
	{
		public ushort Index, Generation;
	}

	/// <summary>
	/// b3BodyId, b3ShapeId and b3JointId, which are laid out the same.
	/// </summary>
	[StructLayout( LayoutKind.Sequential )]
	public struct Id
	{
		public int Index;
		public ushort World, Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactId
	{
		public int Index;
		public ushort World;
		public short Padding;
		public uint Generation;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct WorldDef
	{
		public Vec3 Gravity;
		public float RestitutionThreshold;
		public int RestitutionIterations;
		public byte EnableRestitutionPropagation;
		public float HitEventThreshold, ContactHertz, ContactDampingRatio, ContactSpeed, MaximumLinearSpeed, IsotropicInertiaTolerance;
		public nint FrictionCallback, RestitutionCallback;
		public byte EnableSleep, EnableContinuous;
		public uint WorkerCount;
		public nint EnqueueTask, FinishTask, UserTaskContext, UserData, CreateDebugShape, DestroyDebugShape, UserDebugShapeContext;
		public int StaticShapes, DynamicShapes, StaticBodies, DynamicBodies, Contacts;
		public int InternalValue;
	}

	public enum BodyType
	{
		Static,
		Kinematic,
		Dynamic
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyDef
	{
		public BodyType Type;
		public Vec3 Position;
		public Quat Rotation;
		public Vec3 LinearVelocity, AngularVelocity;
		public float LinearDamping, AngularDamping, GravityScale, SleepThreshold, SafetyFactor;
		public nint Name, UserData;
		public byte FixedRotation, EnableSleep, IsAwake, IsBullet, IsEnabled, AllowFastRotation, EnableContactRecycling;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct SurfaceMaterial
	{
		public float Friction, Restitution, RollingResistance;
		public Vec3 TangentVelocity;
		public ulong UserMaterialId;
		public uint CustomColor, Padding;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Filter
	{
		public ulong Category, Mask;
		public int Group;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ShapeDef
	{
		public nint Name, UserData, Materials;
		public int MaterialCount;
		public SurfaceMaterial Material;
		public float Density, ExplosionScale;
		public Filter Filter;
		public byte EnableCustomFiltering, IsSensor, EnableSensorEvents, EnableContactEvents, EnableHitEvents, EnablePreSolveEvents, InvokeContactCreation, UpdateBodyMass, EnableSpeculativeContact;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct Sphere
	{
		public Vec3 Center;
		public float Radius;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct JointDef
	{
		public nint UserData;
		public Id BodyA, BodyB;
		public Pose FrameA, FrameB;
		public float ForceThreshold, TorqueThreshold, ConstraintHertz, ConstraintDampingRatio, DrawScale;
		public byte CollideConnected;
		public int InternalValue;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct RevoluteJointDef
	{
		public JointDef Base;
		public float TargetAngle;
		public byte EnableSpring;
		public float Hertz, DampingRatio, MaxSpringTorque;
		public byte EnableLimit;
		public float LowerAngle, UpperAngle;
		public byte EnableMotor;
		public float MaxMotorTorque, MotorSpeed;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyMoveEvent
	{
		public nint UserData;
		public Pose Transform;
		public Id Body;
		public byte FellAsleep;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct BodyEvents
	{
		public BodyMoveEvent* Moves;
		public int Count;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactHitEvent
	{
		public Id ShapeA, ShapeB;
		public ContactId Contact;
		public Vec3 Point, Normal;
		public float ApproachSpeed;
		public Vec3 LinearVelocityA, AngularVelocityA, LinearVelocityB, AngularVelocityB;
		public ulong MaterialA, MaterialB;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct ContactEvents
	{
		public nint Begins, Ends;
		public ContactHitEvent* Hits;
		public int BeginCount, EndCount, HitCount;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct QueryFilter
	{
		public ulong Category, Mask, Id;
		public nint Name;
	}

	[StructLayout( LayoutKind.Sequential )]
	public struct RayResult
	{
		public Id Shape;
		public Vec3 Point, Normal;
		public ulong Material;
		public float Fraction;
		public int Triangle, Child, NodeVisits, LeafVisits;
		public byte Hit;
	}

	[DllImport( Library )] public static extern void b3SetLengthUnitsPerMeter( float units );

	[DllImport( Library )] public static extern WorldDef b3DefaultWorldDef();
	[DllImport( Library )] public static extern BodyDef b3DefaultBodyDef();
	[DllImport( Library )] public static extern ShapeDef b3DefaultShapeDef();
	[DllImport( Library )] public static extern RevoluteJointDef b3DefaultRevoluteJointDef();
	[DllImport( Library )] public static extern QueryFilter b3DefaultQueryFilter();

	[DllImport( Library )] public static extern WorldId b3CreateWorld( WorldDef* def );
	[DllImport( Library )] public static extern void b3DestroyWorld( WorldId world );
	[DllImport( Library )] public static extern void b3World_Step( WorldId world, float delta, int subSteps );
	[DllImport( Library )] public static extern BodyEvents b3World_GetBodyEvents( WorldId world );
	[DllImport( Library )] public static extern ContactEvents b3World_GetContactEvents( WorldId world );
	[DllImport( Library )] public static extern RayResult b3World_CastRayClosest( WorldId world, Vec3 origin, Vec3 translation, QueryFilter filter );

	[DllImport( Library )] public static extern Id b3CreateBody( WorldId world, BodyDef* def );
	[DllImport( Library )] public static extern Vec3 b3Body_GetPosition( Id body );
	[DllImport( Library )] public static extern Quat b3Body_GetRotation( Id body );
	[DllImport( Library )] public static extern void b3Body_SetTransform( Id body, Vec3 position, Quat rotation );
	[DllImport( Library )] public static extern Vec3 b3Body_GetLinearVelocity( Id body );
	[DllImport( Library )] public static extern void b3Body_SetLinearVelocity( Id body, Vec3 velocity );
	[DllImport( Library )] public static extern void b3Body_SetAwake( Id body, byte awake );
	[DllImport( Library )] public static extern byte b3Body_IsAwake( Id body );
	[DllImport( Library )] public static extern float b3Body_GetMass( Id body );

	[DllImport( Library )] public static extern Id b3CreateSphereShape( Id body, ShapeDef* def, Sphere* sphere );
	[DllImport( Library )] public static extern Id b3CreateHullShape( Id body, ShapeDef* def, nint hull );
	[DllImport( Library )] public static extern nint b3CreateHull( Vec3* points, int count, int maxVertices );
	[DllImport( Library )] public static extern void b3DestroyHull( nint hull );

	[DllImport( Library )] public static extern Id b3CreateRevoluteJoint( WorldId world, RevoluteJointDef* def );
}
