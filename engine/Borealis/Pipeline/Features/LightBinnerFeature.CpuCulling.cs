using System.Numerics;

namespace Borealis.Features;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

internal sealed partial class LightBinnerFeature
{
	/// <summary>
	/// Sort lights into clusters on the CPU, for drivers the culling shader doesn't run on: a Quest 2's ends the process. Only
	/// lights are, not probes or decals, which the mobile surface shaders leave out. Read by each binner as it's made.
	/// </summary>
	internal static bool CullLightsOnCpu { get; set; }

	/// <summary>
	/// A smaller grid, as the CPU fills it and uploads it every frame.
	/// </summary>
	const int CpuClusterCountX = 16, CpuClusterCountY = 8, CpuClusterCountZ = 24;

	const int CpuMaxLightsPerCluster = 32;

	/// <summary>
	/// ClusterFeature_LightModulators and ClusterFeature_Overflow, where a count has them (cluster_culling.slangh).
	/// </summary>
	const uint ModulatorsBit = 1u << 16, OverflowBit = 0x8000u << 16;

	/// <summary>
	/// A cluster in view space, but with z forward.
	/// </summary>
	readonly record struct ClusterBox( Vector3 Min, Vector3 Max, Vector3 Center, float Radius );

	readonly UploadRing<uint> cpuCountRing = new( "Borealis CPU ClusterItemCounts" );
	readonly UploadRing<uint> cpuIndexRing = new( "Borealis CPU ClusterItemIndices" );
	uint[] cpuCounts = [], cpuIndices = [];
	bool cpuListsEmpty;
	ClusterBox[] clusterBoxes = [];
	(Matrix4x4 Projection, float Near, float Far) boxesFor;

	/// <summary>
	/// The culling shader's lists of the lights in each cluster, uploaded.
	/// </summary>
	(GpuBuffer Counts, GpuBuffer Indices) CullOnCpu( GpuContext context, RenderView view, float near, float far )
	{
		// The last ones say there are none already
		if ( DynamicCount == 0 && cpuListsEmpty && cpuCountRing.Current is { } counts ) return (counts, cpuIndexRing.Current);
		cpuListsEmpty = DynamicCount == 0;

		if ( cpuCounts.Length == 0 ) cpuCounts = new uint[gridClusters * 3];
		cpuCounts.AsSpan( 0, gridClusters ).Clear();
		var indices = Math.Max( gridClusters * lightCapacity, 1 );
		if ( cpuIndices.Length < indices ) cpuIndices = new uint[indices];

		if ( DynamicCount > 0 )
		{
			MakeClusterBoxes( view, near, far );
			for ( int i = 0; i < DynamicCount; i++ ) AddToClusters( view, (uint)i, near, far );
		}

		return (cpuCountRing.Upload( context, cpuCounts ), cpuIndexRing.Upload( context, cpuIndices.AsSpan( 0, indices ) ));
	}

	void MakeClusterBoxes( RenderView view, float near, float far )
	{
		// They turn with the camera, so they stay the same until its lens changes. Jitter moves them by less than a pixel
		Matrix4x4 projection = view.UnjitteredViewToProjection;
		if ( clusterBoxes.Length == gridClusters && boxesFor == (projection, near, far) ) return;
		if ( clusterBoxes.Length != gridClusters ) clusterBoxes = new ClusterBox[gridClusters];
		boxesFor = (projection, near, far);

		Matrix4x4.Invert( projection, out var unproject );
		var orthographic = projection.M44 != 0;

		Vector2 AtDepth( int x, int y, float depth )
		{
			var ndc = new Vector4( x * 2f / gridX - 1, 1 - y * 2f / gridY, 1, 1 );
			var point = Vector4.Transform( ndc, unproject );
			var ray = new Vector2( point.X, point.Y ) / point.W;
			return orthographic ? ray : ray * (depth / -(point.Z / point.W));
		}

		for ( int z = 0; z < gridZ; z++ )
		{
			var (front, back) = (SliceToDepth( z, near, far ), SliceToDepth( z + 1, near, far ));
			for ( int y = 0; y < gridY; y++ )
			{
				for ( int x = 0; x < gridX; x++ )
				{
					var (low, high) = (new Vector2( float.MaxValue ), new Vector2( float.MinValue ));
					for ( int corner = 0; corner < 8; corner++ )
					{
						var at = AtDepth( x + (corner & 1), y + (corner >> 1 & 1), corner < 4 ? front : back );
						(low, high) = (Vector2.Min( low, at ), Vector2.Max( high, at ));
					}

					var (min, max) = (new Vector3( low.X, low.Y, front ), new Vector3( high.X, high.Y, back ));
					clusterBoxes[x + gridX * (y + gridY * z)] = new ClusterBox( min, max, (min + max) * 0.5f, (max - min).Length() * 0.5f );
				}
			}
		}
	}

	float SliceToDepth( int slice, float near, float far ) => near * MathF.Pow( far / near, slice / (float)gridZ );

	/// <summary>
	/// The culling shader's tests: the light's sphere against the cluster's box, and a spot's cone against its sphere.
	/// </summary>
	void AddToClusters( RenderView view, uint index, float near, float far )
	{
		ref readonly var light = ref lights[index];
		Vector3 right = view.Rotation.Right, up = view.Rotation.Up, forward = view.Rotation.Forward;
		Vector3 ToView( Vector3 v ) => new( Vector3.Dot( v, right ), Vector3.Dot( v, up ), Vector3.Dot( v, forward ) );

		Vector3 camera = view.Position;
		var apex = ToView( new Vector3( light.Row0.w, light.Row1.w, light.Row2.w ) - camera );
		var axis = ToView( new Vector3( light.Row0.x, light.Row1.x, light.Row2.x ) );
		var (center, radius) = (apex, light.Radius);

		// The smallest sphere around a cone that ends at the light's range
		var cosine = light.SpotLightInnerOuterConeCosines.y;
		var cone = light.SpotLightInnerOuterConeCosines.x != 0 && cosine > 0;
		var sine = cone ? MathF.Sqrt( MathF.Max( 1 - cosine * cosine, 0 ) ) : 0;
		if ( cone ) (center, radius) = cosine >= 0.70710678f
			? (apex + axis * (light.Radius / (2 * cosine)), light.Radius / (2 * cosine))
			: (apex + axis * (light.Radius * cosine), light.Radius * sine);

		if ( center.Z + radius < near || center.Z - radius > far ) return;
		var perSlice = gridZ / MathF.Log( far / near );
		int Slice( float depth ) => Math.Clamp( (int)(MathF.Log( MathF.Max( depth, near ) / near ) * perSlice), 0, gridZ - 1 );
		var features = light.LightModulatorCount > 0 ? ModulatorsBit : 0;

		// A slice more at each end, for rounding. The boxes decide
		var last = Math.Min( Slice( center.Z + radius ) + 1, gridZ - 1 );
		for ( int cluster = Math.Max( Slice( center.Z - radius ) - 1, 0 ) * gridX * gridY; cluster < (last + 1) * gridX * gridY; cluster++ )
		{
			ref readonly var box = ref clusterBoxes[cluster];
			if ( Vector3.DistanceSquared( Vector3.Clamp( center, box.Min, box.Max ), center ) > radius * radius ) continue;
			if ( cone )
			{
				var toBox = box.Center - apex;
				var along = Vector3.Dot( toBox, axis );
				var across = MathF.Sqrt( MathF.Max( toBox.LengthSquared() - along * along, 0 ) );
				if ( cosine * across - along * sine > box.Radius || along > box.Radius + light.Radius || along < -box.Radius ) continue;
			}

			// Lights come most important first, so what doesn't fit is the least
			ref var count = ref cpuCounts[cluster];
			var used = (int)(count & 0xffff);
			if ( used == lightCapacity )
			{
				count |= OverflowBit;
				continue;
			}

			cpuIndices[cluster * lightCapacity + used] = index;
			count = count + 1 | features;
		}
	}
}
