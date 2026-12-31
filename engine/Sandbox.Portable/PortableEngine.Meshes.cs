using System.Runtime.InteropServices;
using Borealis.Source2.Models;
using NativeEngine;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	static void InstallMeshes()
	{
		MeshGlue.__N.MeshGlue_CreateRenderMesh = &MeshCreate;
		MeshGlue.__N.MeshGlue_SetMeshMaterial = &MeshSetMaterial;
		MeshGlue.__N.MeshGlue_SetMeshPrimType = &MeshSetPrimitive;
		MeshGlue.__N.MeshGlue_SetMeshBounds = &MeshSetBounds;
		MeshGlue.__N.MeshGlue_SetMeshUvDensity = &MeshSetUvDensity;
		MeshGlue.__N.MeshGlue_SetMeshVertexRange = &MeshSetVertexRange;
		MeshGlue.__N.MeshGlue_SetMeshIndexRange = &MeshSetIndexRange;
		MeshGlue.__N.MeshGlue_AddMeshDrawCall = &MeshAddDraw;
		MeshGlue.__N.MeshGlue_SetMeshVertexBuffer = &MeshNothing;
		MeshGlue.__N.MeshGlue_SetMeshIndexBuffer = &MeshNothing;
		MeshGlue.__N.MeshGlue_SetMeshMorphData = &MeshMorphs;
		MeshGlue.__N.MeshGlue_TriangulatePolygon = &TriangulatePolygon;
		MeshGlue.__N.MeshGlue_BuildAggregateData = &BuildPhysics;
	}

	static PortableMesh Mesh( IntPtr self ) => Handle.Get<PortableMesh>( self );

	// The whole mesh's settings go to every draw, as the engine makes them before it adds parts
	static void EachDraw( IntPtr self, Action<PortableDraw> change ) => Mesh( self )?.Draws.ForEach( change );

	[UnmanagedCallersOnly]
	static IntPtr MeshCreate( IntPtr material, int primitive, IntPtr name ) => Handle.Make( new PortableMesh
	{
		Name = Text.From( name ),
		WholeDraw = true,
		Draws = [new PortableDraw { Material = new MaterialSlot( material ), Primitive = (PrimitiveKind)primitive }],
	} );

	[UnmanagedCallersOnly]
	static void MeshSetMaterial( IntPtr self, IntPtr material )
	{
		if ( Mesh( self )?.Draws.FirstOrDefault() is not { } draw ) return;
		var old = draw.Material;
		draw.Material = new MaterialSlot( material );
		old?.Dispose();
	}

	[UnmanagedCallersOnly] static void MeshSetPrimitive( IntPtr self, int primitive ) => EachDraw( self, x => x.Primitive = (PrimitiveKind)primitive );
	[UnmanagedCallersOnly] static void MeshSetUvDensity( IntPtr self, float density ) => EachDraw( self, x => x.UvDensity = density );
	[UnmanagedCallersOnly] static void MeshSetVertexRange( IntPtr self, int start, int count ) => EachDraw( self, x => (x.BaseVertex, x.VertexCount) = (start, count) );
	[UnmanagedCallersOnly] static void MeshSetIndexRange( IntPtr self, int start, int count ) => EachDraw( self, x => (x.StartIndex, x.IndexCount) = (start, count) );
	[UnmanagedCallersOnly] static void MeshNothing( IntPtr self ) { }
	/// <summary>
	/// The names of its morphs, one after another in UTF-8. The renderer has the rest from the engine's mesh.
	/// </summary>
	[UnmanagedCallersOnly]
	static void MeshMorphs( IntPtr self, int vertices, IntPtr morphs, int count, IntPtr names )
	{
		var flexes = new string[count];
		for ( var i = 0; i < count; i++ )
		{
			var morph = ((Mesh.MorphNativeDesc*)morphs)[i];
			flexes[i] = System.Text.Encoding.UTF8.GetString( (byte*)names + morph.NameOffset, morph.NameLength );
		}

		Handle.Get<PortableMesh>( self ).Flexes = flexes;
	}


	[UnmanagedCallersOnly]
	static void MeshSetBounds( IntPtr self, Vector3* mins, Vector3* maxs )
	{
		if ( Mesh( self ) is { } mesh ) (mesh.Mins, mesh.Maxs) = (*mins, *maxs);
	}

	[UnmanagedCallersOnly]
	static int MeshAddDraw( IntPtr self, IntPtr material, int primitive, int startIndex, int indexCount, int startVertex, int vertexCount )
	{
		if ( Mesh( self ) is not { } mesh ) return 0;

		// The first part takes the place of a mesh's own draw without a material
		var first = mesh.Draws.FirstOrDefault();
		if ( mesh.WholeDraw && first?.Material.Name is null )
		{
			first?.Material.Dispose();
			mesh.Draws.Clear();
		}

		mesh.WholeDraw = false;
		mesh.Draws.Add( new PortableDraw
		{
			Material = new MaterialSlot( material ),
			Primitive = (PrimitiveKind)primitive,
			StartIndex = startIndex,
			IndexCount = indexCount,
			BaseVertex = startVertex,
			VertexCount = vertexCount,
			UvDensity = first?.UvDensity ?? 0,
		} );
		return 1;
	}

	[UnmanagedCallersOnly]
	static int TriangulatePolygon( IntPtr vertices, int count, IntPtr indices, int capacity )
		=> Triangulate( new ReadOnlySpan<Vector3>( (void*)vertices, count ), new Span<int>( (void*)indices, capacity ) );

	/// <summary>
	/// Cut a flat polygon's corners off one at a time, the best shaped first, wound the way it is. Returns how many indices it took.
	/// </summary>
	internal static int Triangulate( ReadOnlySpan<Vector3> points, Span<int> indices )
	{
		if ( points.Length < 3 ) return 0;

		var normal = Vector3.Zero;
		for ( var i = 0; i < points.Length; i++ )
			normal += Vector3.Cross( points[i] - points[0], points[(i + 1) % points.Length] - points[0] );

		// Seen from the side it's biggest from
		var size = new Vector3( MathF.Abs( normal.x ), MathF.Abs( normal.y ), MathF.Abs( normal.z ) );
		var flat = new Vector2[points.Length];
		for ( var i = 0; i < flat.Length; i++ )
		{
			var p = points[i];
			flat[i] = size.z >= size.x && size.z >= size.y ? (normal.z >= 0 ? new( p.x, p.y ) : new( p.y, p.x ))
				: size.x >= size.y ? (normal.x >= 0 ? new( p.y, p.z ) : new( p.z, p.y ))
				: normal.y >= 0 ? new( p.z, p.x ) : new( p.x, p.z );
		}

		var left = Enumerable.Range( 0, points.Length ).ToList();
		var written = 0;
		while ( left.Count >= 3 && written + 3 <= indices.Length )
		{
			var best = -1;
			var bestShape = float.MinValue;
			for ( var i = 0; i < left.Count; i++ )
			{
				var (a, b, c) = (left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count]);
				var area = Turn( flat[a], flat[b], flat[c] );
				if ( left.Count > 3 && (area <= 0 || Covers( flat, left, a, b, c )) ) continue;

				var longest = MathF.Max( (flat[a] - flat[b]).LengthSquared, MathF.Max( (flat[b] - flat[c]).LengthSquared, (flat[c] - flat[a]).LengthSquared ) );
				var shape = longest > 0 ? area / longest : 0;
				if ( shape > bestShape ) (best, bestShape) = (i, shape);
			}

			// Nothing can be cut from what crosses itself or has no area: take any corner, so that every point is used
			if ( best < 0 ) best = 0;
			indices[written++] = left[(best + left.Count - 1) % left.Count];
			indices[written++] = left[best];
			indices[written++] = left[(best + 1) % left.Count];
			left.RemoveAt( best );
		}

		return written;
	}

	static float Turn( Vector2 a, Vector2 b, Vector2 c ) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

	static bool Covers( Vector2[] flat, List<int> left, int a, int b, int c )
	{
		foreach ( var i in left )
		{
			var p = flat[i];
			if ( i == a || i == b || i == c || p == flat[a] || p == flat[b] || p == flat[c] ) continue;
			if ( Turn( flat[a], flat[b], p ) >= 0 && Turn( flat[b], flat[c], p ) >= 0 && Turn( flat[c], flat[a], p ) >= 0 ) return true;
		}

		return false;
	}
}
