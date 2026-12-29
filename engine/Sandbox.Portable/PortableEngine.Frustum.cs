using System.Runtime.InteropServices;
using NativeEngine;
using Matrix4x4 = System.Numerics.Matrix4x4;

namespace Sandbox.Portable;

/// <summary>
/// A camera's view and projection, as engine2's CFrustum gives them: for column vectors, looking down -z.
/// </summary>
internal sealed class PortableFrustum
{
	public Vector3 Position { get; private set; }
	public Angles Angles { get; private set; }
	public float Near { get; private set; }
	public float Far { get; private set; }
	public float Fov { get; private set; }
	public float Aspect { get; private set; } = 1;
	public bool Orthographic { get; private set; }

	public Matrix4x4 View { get; private set; } = Matrix4x4.Identity;
	public Matrix4x4 InvView { get; private set; } = Matrix4x4.Identity;
	public Matrix4x4 Proj { get; private set; } = Matrix4x4.Identity;
	public Matrix4x4 InvProj { get; private set; } = Matrix4x4.Identity;
	public Matrix4x4 ReverseProj { get; private set; } = Matrix4x4.Identity;
	public Matrix4x4 InvReverseProj { get; private set; } = Matrix4x4.Identity;

	readonly Vector3[] normals = new Vector3[6];
	readonly float[] distances = new float[6];

	// How big something is on screen, whatever part of the picture is drawn
	float scale;

	public void Perspective( Vector3 position, Angles angles, float near, float far, float fov, float aspect, Vector2 bottomLeft, Vector2 topRight )
	{
		(Position, Angles, Near, Far, Fov, Aspect, Orthographic) = (position, angles, near, far, fov, aspect, false);
		scale = 1 / MathF.Tan( fov * MathF.PI / 360 );
		var size = topRight - bottomLeft;
		var sum = topRight + bottomLeft;
		var (x, y, offsetX, offsetY) = (scale * 2 / size.x, scale * aspect * 2 / size.y, sum.x / size.x, sum.y / size.y);

		(Matrix4x4, Matrix4x4) Make( float c, float d ) => (
			new Matrix4x4( x, 0, offsetX, 0, 0, y, offsetY, 0, 0, 0, c, d, 0, 0, -1, 0 ),
			new Matrix4x4( 1 / x, 0, 0, offsetX / x, 0, 1 / y, 0, offsetY / y, 0, 0, 0, -1, 0, 0, 1 / d, c / d ));

		var depth = far - near;
		(Proj, InvProj) = Make( -far / depth, -far * near / depth );
		(ReverseProj, InvReverseProj) = Make( near / depth, far * near / depth );
		Place( Rotation.From( angles ) );
	}

	public void Orthogonal( Vector3 position, Angles angles, float near, float far, float width, float height )
	{
		(Position, Angles, Near, Far, Fov, Aspect, Orthographic) = (position, angles, near, far, -1, width / height, true);
		SetSize( width, height );
		Place( Rotation.From( angles ) );
	}

	/// <summary>
	/// How much of the world an orthographic camera sees. A perspective one sees the same whatever the picture's size.
	/// </summary>
	public void SetSize( float width, float height )
	{
		if ( !Orthographic ) return;
		scale = 2 / width;

		(Matrix4x4, Matrix4x4) Make( float c, float d ) => (
			new Matrix4x4( 2 / width, 0, 0, 0, 0, 2 / height, 0, 0, 0, 0, c, d, 0, 0, 0, 1 ),
			new Matrix4x4( width / 2, 0, 0, 0, 0, height / 2, 0, 0, 0, 0, 1 / c, -d / c, 0, 0, 0, 1 ));

		var depth = Far - Near;
		(Proj, InvProj) = Make( -1 / depth, -Near / depth );
		(ReverseProj, InvReverseProj) = Make( 1 / depth, Far / depth );
		SetPlanes();
	}

	void Place( Rotation rotation )
	{
		var (right, up, back, at) = (rotation.Right, rotation.Up, rotation.Backward, Position);
		View = new Matrix4x4(
			right.x, right.y, right.z, -Vector3.Dot( right, at ),
			up.x, up.y, up.z, -Vector3.Dot( up, at ),
			back.x, back.y, back.z, -Vector3.Dot( back, at ),
			0, 0, 0, 1 );
		InvView = new Matrix4x4( right.x, up.x, back.x, at.x, right.y, up.y, back.y, at.y, right.z, up.z, back.z, at.z, 0, 0, 0, 1 );
		SetPlanes();
	}

	/// <summary>
	/// Right, left, top, bottom, near and far, facing in, with the camera as the origin.
	/// </summary>
	void SetPlanes()
	{
		var turn = View;
		(turn.M14, turn.M24, turn.M34) = (0, 0, 0);
		var m = Proj * turn;
		for ( var i = 0; i < 6; i++ )
		{
			var (row, sign) = (i / 2, i is 0 or 2 or 5 ? -1 : 1);
			var normal = new Vector3( m[3, 0] + sign * m[row, 0], m[3, 1] + sign * m[row, 1], m[3, 2] + sign * m[row, 2] );
			var length = normal.Length;
			normals[i] = normal / length;
			distances[i] = -(m[3, 3] + sign * m[row, 3]) / length;
		}
	}

	public (Vector3 Normal, float Distance) Plane( int index ) => (normals[index], distances[index]);

	public bool Touches( BBox box )
	{
		var (center, extents) = (box.Center - Position, box.Extents);
		for ( var i = 0; i < 6; i++ )
		{
			var n = normals[i];
			if ( Vector3.Dot( n, center ) + MathF.Abs( n.x ) * extents.x + MathF.Abs( n.y ) * extents.y + MathF.Abs( n.z ) * extents.z < distances[i] ) return false;
		}

		return true;
	}

	public static Vector4 Transform( in Matrix4x4 m, Vector4 p ) => new(
		m.M11 * p.x + m.M12 * p.y + m.M13 * p.z + m.M14 * p.w,
		m.M21 * p.x + m.M22 * p.y + m.M23 * p.z + m.M24 * p.w,
		m.M31 * p.x + m.M32 * p.y + m.M33 * p.z + m.M34 * p.w,
		m.M41 * p.x + m.M42 * p.y + m.M43 * p.z + m.M44 * p.w );

	/// <summary>
	/// A point from -1 to 1 in the picture, on the near plane.
	/// </summary>
	public Vector3 ToWorld( Vector2 point )
	{
		var world = Transform( InvView * InvProj, new Vector4( point.x, point.y, 0, 1 ) );
		return new Vector3( world.x, world.y, world.z ) / world.w;
	}

	public Vector4 ToClip( Vector3 point ) => Transform( Proj * View, new Vector4( point.x, point.y, point.z, 1 ) );
	public float ScreenSize( Vector3 center, float radius ) => Orthographic ? radius * scale : radius * scale / Vector3.DistanceBetween( center, Position );
}

static unsafe partial class PortableEngine
{
	static void InstallFrustum()
	{
		CFrustum.__N.CFrustum_Create = &FrustumCreate;
		CFrustum.__N.CFrustum_Delete = &HandleRelease;
		CFrustum.__N.CFrustum_InitCamera = &FrustumPart;
		CFrustum.__N.CFrustum_InitCamera_1 = &FrustumPerspective;
		CFrustum.__N.CFrustum_InitOrthoCamera = &FrustumOrthographic;
		CFrustum.__N.CFrustum_SetCameraWidthHeight = &FrustumSize;
		CFrustum.__N.CFrustum_BuildFrustumFromVectors = &FrustumFromVectors;
		CFrustum.__N.CFrustum_GetView = &FrustumView;
		CFrustum.__N.CFrustum_GetProj = &FrustumProj;
		CFrustum.__N.CFrustum_GetInvProj = &FrustumInvProj;
		CFrustum.__N.CFrustum_GetReverseZProj = &FrustumReverseProj;
		CFrustum.__N.CFrustum_GetInvReverseZProj = &FrustumInvReverseProj;
		CFrustum.__N.CFrustum_GetViewProj = &FrustumViewProj;
		CFrustum.__N.CFrustum_GetInvViewProj = &FrustumInvViewProj;
		CFrustum.__N.CFrustum_GetReverseZViewProj = &FrustumReverseViewProj;
		CFrustum.__N.CFrustum_GetReverseZViewProjTranspose = &FrustumReverseViewProjTranspose;
		CFrustum.__N.CFrustum_GetInvReverseZViewProj = &FrustumInvReverseViewProj;
		CFrustum.__N.CFrustum_GetInvReverseZViewProjTranspose = &FrustumInvReverseViewProjTranspose;
		CFrustum.__N.CFrustum_BoundingVolumeIntersectsFrustum = &FrustumTouches;
		CFrustum.__N.CFrustum_ScreenTransform = (delegate* unmanaged< IntPtr, Vector3*, out Vector3, int >)(delegate* unmanaged< IntPtr, Vector3*, Vector3*, int >)&FrustumToScreen;
		CFrustum.__N.CFrustum_WorldToView = (delegate* unmanaged< IntPtr, Vector3*, out Vector2, void >)(delegate* unmanaged< IntPtr, Vector3*, Vector2*, void >)&FrustumWorldToView;
		CFrustum.__N.CFrustum_ViewToWorld = (delegate* unmanaged< IntPtr, Vector2*, out Vector3, void >)(delegate* unmanaged< IntPtr, Vector2*, Vector3*, void >)&FrustumViewToWorld;
		CFrustum.__N.CFrustum_IsOrthographic = &FrustumIsOrthographic;
		CFrustum.__N.CFrustum_GetCameraPosition = &FrustumPosition;
		CFrustum.__N.CFrustum_GetCameraAngles = &FrustumAngles;
		CFrustum.__N.CFrustum_GetCameraNearPlane = &FrustumNear;
		CFrustum.__N.CFrustum_GetCameraFarPlane = &FrustumFar;
		CFrustum.__N.CFrustum_GetCameraFOV = &FrustumFov;
		CFrustum.__N.CFrustum_GetCameraAspect = &FrustumAspect;
		CFrustum.__N.CFrustum_GetPlane = (delegate* unmanaged< IntPtr, int, out Vector3, out float, void >)(delegate* unmanaged< IntPtr, int, Vector3*, float*, void >)&FrustumPlane;
		CFrustum.__N.CFrustum_ComputeScreenSize = &FrustumScreenSize;
	}

	static PortableFrustum Frustum( IntPtr self ) => Handle.Get<PortableFrustum>( self );

	[UnmanagedCallersOnly] static IntPtr FrustumCreate() => Handle.Make( new PortableFrustum() );

	[UnmanagedCallersOnly]
	static void FrustumPart( IntPtr self, Vector3* position, Angles* angles, float near, float far, float fov, float aspect, float left, float bottom, float right, float top )
		=> Frustum( self ).Perspective( *position, *angles, near, far, fov, aspect, new( left, bottom ), new( right, top ) );

	[UnmanagedCallersOnly]
	static void FrustumPerspective( IntPtr self, Vector3* position, Angles* angles, float near, float far, float fov, float aspect )
		=> Frustum( self ).Perspective( *position, *angles, near, far, fov, aspect, new( -1, -1 ), new( 1, 1 ) );

	[UnmanagedCallersOnly]
	static void FrustumOrthographic( IntPtr self, Vector3* position, Angles* angles, float near, float far, float width, float height )
		=> Frustum( self ).Orthogonal( *position, *angles, near, far, width, height );

	[UnmanagedCallersOnly]
	static void FrustumFromVectors( IntPtr self, Vector3* origin, float near, float far, float fov, float aspect, Vector3* forward, Vector3* left, Vector3* up )
		=> Frustum( self ).Perspective( *origin, Rotation.LookAt( *forward, *up ).Angles(), near, far, fov, aspect, new( -1, -1 ), new( 1, 1 ) );

	[UnmanagedCallersOnly] static void FrustumSize( IntPtr self, float width, float height ) => Frustum( self ).SetSize( width, height );
	[UnmanagedCallersOnly] static Matrix FrustumView( IntPtr self ) => Frustum( self ).View;
	[UnmanagedCallersOnly] static Matrix FrustumProj( IntPtr self ) => Frustum( self ).Proj;
	[UnmanagedCallersOnly] static Matrix FrustumInvProj( IntPtr self ) => Frustum( self ).InvProj;
	[UnmanagedCallersOnly] static Matrix FrustumReverseProj( IntPtr self ) => Frustum( self ).ReverseProj;
	[UnmanagedCallersOnly] static Matrix FrustumInvReverseProj( IntPtr self ) => Frustum( self ).InvReverseProj;
	[UnmanagedCallersOnly] static Matrix FrustumViewProj( IntPtr self ) => Frustum( self ).Proj * Frustum( self ).View;
	[UnmanagedCallersOnly] static Matrix FrustumInvViewProj( IntPtr self ) => Frustum( self ).InvView * Frustum( self ).InvProj;
	[UnmanagedCallersOnly] static Matrix FrustumReverseViewProj( IntPtr self ) => Frustum( self ).ReverseProj * Frustum( self ).View;
	[UnmanagedCallersOnly] static Matrix FrustumReverseViewProjTranspose( IntPtr self ) => Matrix4x4.Transpose( Frustum( self ).ReverseProj * Frustum( self ).View );
	[UnmanagedCallersOnly] static Matrix FrustumInvReverseViewProj( IntPtr self ) => Frustum( self ).InvView * Frustum( self ).InvReverseProj;
	[UnmanagedCallersOnly] static Matrix FrustumInvReverseViewProjTranspose( IntPtr self ) => Matrix4x4.Transpose( Frustum( self ).InvView * Frustum( self ).InvReverseProj );
	[UnmanagedCallersOnly] static int FrustumTouches( IntPtr self, BBox* box ) => Frustum( self ).Touches( *box ) ? 1 : 0;

	/// <summary>
	/// Whether the point is behind the camera, and where it is in the picture, far outside of it when it's behind.
	/// </summary>
	[UnmanagedCallersOnly]
	static int FrustumToScreen( IntPtr self, Vector3* point, Vector3* screen )
	{
		var clip = Frustum( self ).ToClip( *point );
		var behind = clip.w < 0.001f;
		*screen = new Vector3( clip.x, clip.y, 0 ) * (behind ? 100000 : 1 / clip.w);
		return behind ? 1 : 0;
	}

	[UnmanagedCallersOnly]
	static void FrustumWorldToView( IntPtr self, Vector3* point, Vector2* view )
	{
		var clip = Frustum( self ).ToClip( *point );
		*view = new Vector2( clip.x, clip.y ) / clip.w;
	}

	[UnmanagedCallersOnly] static void FrustumViewToWorld( IntPtr self, Vector2* view, Vector3* point ) => *point = Frustum( self ).ToWorld( *view );
	[UnmanagedCallersOnly] static int FrustumIsOrthographic( IntPtr self ) => Frustum( self ).Orthographic ? 1 : 0;
	[UnmanagedCallersOnly] static Vector3 FrustumPosition( IntPtr self ) => Frustum( self ).Position;
	[UnmanagedCallersOnly] static Angles FrustumAngles( IntPtr self ) => Frustum( self ).Angles;
	[UnmanagedCallersOnly] static float FrustumNear( IntPtr self ) => Frustum( self ).Near;
	[UnmanagedCallersOnly] static float FrustumFar( IntPtr self ) => Frustum( self ).Far;
	[UnmanagedCallersOnly] static float FrustumFov( IntPtr self ) => Frustum( self ).Fov;
	[UnmanagedCallersOnly] static float FrustumAspect( IntPtr self ) => Frustum( self ).Aspect;
	[UnmanagedCallersOnly] static float FrustumScreenSize( IntPtr self, Vector3* center, float radius ) => Frustum( self ).ScreenSize( *center, radius );
	[UnmanagedCallersOnly] static void FrustumPlane( IntPtr self, int index, Vector3* normal, float* distance ) => (*normal, *distance) = Frustum( self ).Plane( index );
}
