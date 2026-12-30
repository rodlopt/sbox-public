// The engine calls some of engine2's functions without telling the garbage collector (SuppressGCTransition), which only native
// code may be called with. Those read a field or a bone, and they're here. The rest of what stands in for engine2 is C#.
// The structs match Handle and AnimationInstance in C#.
#include <math.h>
#include <stdint.h>
#include <string.h>

#ifdef _WIN32
#define EXPORT __declspec( dllexport )
#include <intrin.h>
#define INCREMENT( x ) _InterlockedIncrement( (long volatile*)( x ) )
#else
#define EXPORT __attribute__( ( visibility( "default" ) ) )
#define INCREMENT( x ) __atomic_add_fetch( ( x ), 1, __ATOMIC_ACQ_REL )
#endif

typedef struct { uint32_t a; uint16_t b, c; uint8_t d[8]; } Guid;
typedef struct { float x, y, z; } Vector3;
typedef struct { float x, y, z, w; } Vector4;
typedef struct { Vector3 position, scale; Vector4 rotation; } Transform;
typedef struct { Vector4 rows[3]; } Matrix3x4;

typedef struct
{
	void* object;
	int32_t references;
	int32_t error;
	Guid guid;
	const uint32_t* boneHashes;
	int32_t bones;
	int32_t draws;
} Handle;

EXPORT int32_t HandleIsValid( Handle* h ) { return h->references > 0; }
EXPORT int32_t HandleIsError( Handle* h ) { return h->error; }
EXPORT int32_t HandleIsLoaded( Handle* h ) { return h->references > 0; }
EXPORT Handle* HandleCopy( Handle* h ) { INCREMENT( &h->references ); return h; }
EXPORT void* HandleBinding( Handle* h ) { return h; }
EXPORT Guid HandleGuid( Handle* h ) { return h->guid; }

static int32_t Find( const uint32_t* hashes, int32_t count, uint32_t hash )
{
	for ( int32_t i = 0; i < count; i++ ) if ( hashes[i] == hash ) return i;
	return -1;
}

EXPORT int32_t ModelFindBone( Handle* h, uint32_t hash ) { return Find( h->boneHashes, h->bones, hash ); }
EXPORT int32_t ModelHasDraws( Handle* h ) { return h->draws > 0; }
EXPORT float ModelVisemeMorph( Handle* h, int32_t viseme, int32_t morph ) { return 0; }

EXPORT int32_t ProfilerActive( void ) { return 0; }
EXPORT uint64_t ProfilerBegin( uint32_t scope, uint32_t label ) { return 0; }
EXPORT void ProfilerEnd( uint64_t token ) { }

EXPORT void MemoryCopy( void* to, const void* from, int64_t size ) { memcpy( to, from, (size_t)size ); }

typedef struct
{
	Matrix3x4* bones;
	Matrix3x4* previousBones;
	float* flexWeights;
	int32_t boneCount;
	int32_t flexWeightCount;
	int32_t version;
	int32_t padding;
} Pose;

typedef struct
{
	Pose pose;
	const uint32_t* hashes;
	Transform* world;		// what's drawn
	Transform* previous;	// what was drawn the frame before
	Transform* animated;	// what animation alone says
	Transform* parent;		// each bone from its parent
	Transform* physics;		// where physics has a bone
	uint8_t* hasPhysics;
	Transform place;
	float delta;
	int32_t physicsBones;
	void* object;
} Animation;

static const Transform identity = { { 0, 0, 0 }, { 1, 1, 1 }, { 0, 0, 0, 1 } };

static Vector3 Rotate( Vector4 q, Vector3 v )
{
	Vector3 t = { 2 * ( q.y * v.z - q.z * v.y ), 2 * ( q.z * v.x - q.x * v.z ), 2 * ( q.x * v.y - q.y * v.x ) };
	Vector3 r = { v.x + q.w * t.x + q.y * t.z - q.z * t.y, v.y + q.w * t.y + q.z * t.x - q.x * t.z, v.z + q.w * t.z + q.x * t.y - q.y * t.x };
	return r;
}

static float Over( float a, float b ) { return b != 0 ? a / b : 0; }

static Transform ToLocal( Transform root, Transform t )
{
	Vector4 q = { -root.rotation.x, -root.rotation.y, -root.rotation.z, root.rotation.w }, r = t.rotation;
	Vector3 moved = { t.position.x - root.position.x, t.position.y - root.position.y, t.position.z - root.position.z };
	Vector3 p = Rotate( q, moved );
	Transform result = {
		{ Over( p.x, root.scale.x ), Over( p.y, root.scale.y ), Over( p.z, root.scale.z ) },
		{ Over( t.scale.x, root.scale.x ), Over( t.scale.y, root.scale.y ), Over( t.scale.z, root.scale.z ) },
		{ q.w * r.x + q.x * r.w + q.y * r.z - q.z * r.y, q.w * r.y + q.y * r.w + q.z * r.x - q.x * r.z,
			q.w * r.z + q.z * r.w + q.x * r.y - q.y * r.x, q.w * r.w - q.x * r.x - q.y * r.y - q.z * r.z } };
	return result;
}

static Matrix3x4 ToMatrix( const Transform* t )
{
	Vector4 q = t->rotation;
	Vector3 s = t->scale;
	Matrix3x4 m = { {
		{ ( 1 - 2 * ( q.y * q.y + q.z * q.z ) ) * s.x, 2 * ( q.x * q.y - q.z * q.w ) * s.y, 2 * ( q.x * q.z + q.y * q.w ) * s.z, t->position.x },
		{ 2 * ( q.x * q.y + q.z * q.w ) * s.x, ( 1 - 2 * ( q.x * q.x + q.z * q.z ) ) * s.y, 2 * ( q.y * q.z - q.x * q.w ) * s.z, t->position.y },
		{ 2 * ( q.x * q.z - q.y * q.w ) * s.x, 2 * ( q.y * q.z + q.x * q.w ) * s.y, ( 1 - 2 * ( q.x * q.x + q.y * q.y ) ) * s.z, t->position.z } } };
	return m;
}

#define IN_RANGE( a, bone ) ( ( bone ) >= 0 && ( bone ) < ( a )->pose.boneCount )

EXPORT void* AnimationPose( Animation* a ) { return &a->pose; }
EXPORT float AnimationDelta( Animation* a ) { return a->delta; }
EXPORT int32_t AnimationHasPhysics( Animation* a ) { return a->physicsBones > 0; }
EXPORT void AnimationSetPlace( Animation* a, const Transform* place ) { a->place = *place; }
EXPORT Transform AnimationWorld( Animation* a, int32_t bone ) { return IN_RANGE( a, bone ) ? a->world[bone] : a->place; }
EXPORT Transform AnimationPrevious( Animation* a, int32_t bone ) { return IN_RANGE( a, bone ) ? a->previous[bone] : a->place; }
EXPORT Transform AnimationLocal( Animation* a, int32_t bone ) { return IN_RANGE( a, bone ) ? ToLocal( a->place, a->world[bone] ) : identity; }
EXPORT Transform AnimationAnimated( Animation* a, int32_t bone ) { return IN_RANGE( a, bone ) ? a->animated[bone] : a->place; }
EXPORT Transform AnimationParent( Animation* a, int32_t bone ) { return IN_RANGE( a, bone ) ? a->parent[bone] : identity; }
EXPORT void AnimationSetParent( Animation* a, int32_t bone, const Transform* t ) { if ( IN_RANGE( a, bone ) ) a->parent[bone] = *t; }

EXPORT void AnimationSetWorld( Animation* a, int32_t bone, const Transform* t )
{
	if ( !IN_RANGE( a, bone ) ) return;
	a->world[bone] = *t;
	a->pose.bones[bone] = ToMatrix( t );
}

static int32_t Try( Animation* a, uint32_t name, const Transform* from, Transform* to )
{
	int32_t bone = Find( a->hashes, a->pose.boneCount, name );
	*to = bone < 0 ? identity : from[bone];
	return bone >= 0;
}

EXPORT int32_t AnimationTryWorld( Animation* a, uint32_t name, Transform* to ) { return Try( a, name, a->world, to ); }
EXPORT int32_t AnimationTryAnimated( Animation* a, uint32_t name, Transform* to ) { return Try( a, name, a->animated, to ); }
EXPORT int32_t AnimationTryLocal( Animation* a, uint32_t name, Transform* to )
{
	int32_t found = Try( a, name, a->world, to );
	if ( found ) *to = ToLocal( a->place, *to );
	return found;
}

static void CopyBones( Animation* a, const Transform* from, int32_t count, Transform* to )
{
	int32_t have = count < a->pose.boneCount ? count : a->pose.boneCount;
	if ( have > 0 ) memcpy( to, from, have * sizeof( Transform ) );
	for ( int32_t i = have > 0 ? have : 0; i < count; i++ ) to[i] = identity;
}

EXPORT void AnimationCopyWorld( Animation* a, int32_t count, Transform* to ) { CopyBones( a, a->world, count, to ); }
EXPORT void AnimationCopyPrevious( Animation* a, int32_t count, Transform* to ) { CopyBones( a, a->previous, count, to ); }
EXPORT void AnimationCopyParent( Animation* a, int32_t count, Transform* to ) { CopyBones( a, a->parent, count, to ); }

EXPORT int32_t AnimationClosest( Animation* a, const Vector3* point )
{
	int32_t closest = -1;
	float best = INFINITY;
	for ( int32_t i = 0; i < a->pose.boneCount; i++ )
	{
		Vector3 p = a->world[i].position;
		float x = p.x - point->x, y = p.y - point->y, z = p.z - point->z, distance = x * x + y * y + z * z;
		if ( distance < best ) { best = distance; closest = i; }
	}
	return closest;
}

EXPORT void AnimationClearPhysics( Animation* a )
{
	if ( a->physicsBones > 0 ) memset( a->hasPhysics, 0, a->pose.boneCount );
	a->physicsBones = 0;
}

EXPORT void AnimationSetPhysics( Animation* a, uint16_t bone, const Transform* t )
{
	if ( !IN_RANGE( a, bone ) ) return;
	if ( !a->hasPhysics[bone] ) a->physicsBones++;
	a->hasPhysics[bone] = 1;
	a->physics[bone] = *t;
}

// Physics: a body, a shape and a joint of a model, and a surface. Each starts with a handle, and has the fields the engine sets
// and reads by name.
typedef struct { Vector3 center; float radius; } Sphere;
typedef struct { Vector3 a, b; float radius; } Capsule;
typedef struct { const char* text; int32_t length; uint32_t needsFree; } Text;

typedef struct
{
	Handle handle;
	float m_flMass, m_flInertiaScale, m_flLinearDamping, m_flAngularDamping, m_flGravityScale;
	int32_t m_bOverrideMassCenter;
	Vector3 m_vMassCenterOverride;
} Body;

typedef struct
{
	Handle handle;
	Sphere m_Sphere;
	Capsule m_Capsule;
	uint32_t m_nSurfacePropertyIndex, m_nCollisionAttributeIndex;
} Shape;

typedef struct
{
	Handle handle;
	uint16_t m_nType, m_nBody1, m_nBody2, m_nFlags;
	int32_t m_bEnableCollision, m_bEnableLinearLimit, m_bEnableLinearMotor, m_bEnableSwingLimit, m_bEnableTwistLimit, m_bEnableAngularMotor;
	int32_t m_bLinearMotorIsSpring, m_bAngularMotorIsSpring, m_bOverrideFriction;
	float m_flMaxForce, m_flMaxTorque, m_flLinearFrequency, m_flLinearDampingRatio, m_flAngularFrequency, m_flAngularDampingRatio;
	float m_flLinearStrength, m_flAngularStrength, m_flLinearTargetPosition, m_flAngularTargetAngle, m_flFriction;
	float LinearLimitMin, LinearLimitMax, SwingLimitMin, SwingLimitMax, TwistLimitMin, TwistLimitMax;
	Vector3 m_vLinearTargetVelocity, m_vAngularTargetVelocity;
	Vector4 m_qAngularTargetRotation;
	Transform m_Frame1, m_Frame2;
} Joint;

typedef struct
{
	Handle handle;
	Text m_name;
	uint32_t m_nameHash;
	int32_t m_nIndex, m_AudioSurface, m_bHasScrapeSounds;
} Surface;

typedef struct
{
	Handle handle;
	Text m_name;
	uint8_t m_nInfluences;
} Attachment;

EXPORT int32_t SizeOf( int32_t type )
{
	switch ( type )
	{
		case 0: return sizeof( Handle );
		case 1: return sizeof( Body );
		case 2: return sizeof( Shape );
		case 3: return sizeof( Joint );
		case 4: return sizeof( Surface );
		case 5: return sizeof( Attachment );
		case 6: return sizeof( Animation );
		default: return 0;
	}
}

EXPORT void SurfaceDescribe( Surface* s, const char* name, int32_t length, uint32_t hash, int32_t index )
{
	Text text = { name, length, 0 };
	s->m_name = text;
	s->m_nameHash = hash;
	s->m_nIndex = index;
}

EXPORT void AttachmentDescribe( Attachment* a, const char* name, int32_t length )
{
	Text text = { name, length, 0 };
	a->m_name = text;
	a->m_nInfluences = 1;
}

#define GET( struct, type, name ) EXPORT type Get_##struct##_##name( struct* s ) { return s->name; }
#define VALUE( struct, type, name ) GET( struct, type, name ) EXPORT void Set_##struct##_##name( struct* s, type value ) { s->name = value; }
#define OBJECT( struct, type, name ) GET( struct, type, name ) EXPORT void Set_##struct##_##name( struct* s, const type* value ) { s->name = *value; }

VALUE( Body, float, m_flMass )
VALUE( Body, float, m_flInertiaScale )
VALUE( Body, float, m_flLinearDamping )
VALUE( Body, float, m_flAngularDamping )
VALUE( Body, float, m_flGravityScale )
VALUE( Body, int32_t, m_bOverrideMassCenter )
OBJECT( Body, Vector3, m_vMassCenterOverride )

OBJECT( Shape, Sphere, m_Sphere )
OBJECT( Shape, Capsule, m_Capsule )
VALUE( Shape, uint32_t, m_nSurfacePropertyIndex )
VALUE( Shape, uint32_t, m_nCollisionAttributeIndex )

VALUE( Joint, uint16_t, m_nType )
VALUE( Joint, uint16_t, m_nBody1 )
VALUE( Joint, uint16_t, m_nBody2 )
VALUE( Joint, uint16_t, m_nFlags )
VALUE( Joint, int32_t, m_bEnableCollision )
VALUE( Joint, int32_t, m_bEnableLinearLimit )
VALUE( Joint, int32_t, m_bEnableLinearMotor )
VALUE( Joint, int32_t, m_bEnableSwingLimit )
VALUE( Joint, int32_t, m_bEnableTwistLimit )
VALUE( Joint, int32_t, m_bEnableAngularMotor )
VALUE( Joint, int32_t, m_bLinearMotorIsSpring )
VALUE( Joint, int32_t, m_bAngularMotorIsSpring )
VALUE( Joint, int32_t, m_bOverrideFriction )
VALUE( Joint, float, m_flMaxForce )
VALUE( Joint, float, m_flMaxTorque )
VALUE( Joint, float, m_flLinearFrequency )
VALUE( Joint, float, m_flLinearDampingRatio )
VALUE( Joint, float, m_flAngularFrequency )
VALUE( Joint, float, m_flAngularDampingRatio )
VALUE( Joint, float, m_flLinearStrength )
VALUE( Joint, float, m_flAngularStrength )
VALUE( Joint, float, m_flLinearTargetPosition )
VALUE( Joint, float, m_flAngularTargetAngle )
VALUE( Joint, float, m_flFriction )
VALUE( Joint, float, LinearLimitMin )
VALUE( Joint, float, LinearLimitMax )
VALUE( Joint, float, SwingLimitMin )
VALUE( Joint, float, SwingLimitMax )
VALUE( Joint, float, TwistLimitMin )
VALUE( Joint, float, TwistLimitMax )
OBJECT( Joint, Vector3, m_vLinearTargetVelocity )
OBJECT( Joint, Vector3, m_vAngularTargetVelocity )
OBJECT( Joint, Vector4, m_qAngularTargetRotation )
OBJECT( Joint, Transform, m_Frame1 )
OBJECT( Joint, Transform, m_Frame2 )

GET( Surface, Text, m_name )
GET( Surface, uint32_t, m_nameHash )
GET( Surface, int32_t, m_nIndex )
VALUE( Surface, int32_t, m_AudioSurface )
VALUE( Surface, int32_t, m_bHasScrapeSounds )

GET( Attachment, Text, m_name )
GET( Attachment, uint8_t, m_nInfluences )
