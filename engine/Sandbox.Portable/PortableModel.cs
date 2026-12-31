using Borealis.Source2.Models;

namespace Sandbox.Portable;

/// <summary>
/// A material something draws with: a handle, or a path that's loaded when it's first asked for.
/// </summary>
internal sealed class MaterialSlot : IDisposable
{
	readonly string path;
	IntPtr handle;
	bool loaded;

	public MaterialSlot( string path ) => this.path = path;

	public MaterialSlot( IntPtr material )
	{
		handle = Portable.Handle.Copy( material );
		loaded = true;
	}

	public string Name => loaded ? Portable.Handle.Get<PortableMaterial>( handle )?.Name : path;

	/// <summary>
	/// The material's handle with a reference for whoever asked, null for none.
	/// </summary>
	public IntPtr Take()
	{
		lock ( this )
		{
			if ( !loaded ) handle = PortableEngine.Material( path );
			loaded = true;
			return Portable.Handle.Copy( handle );
		}
	}

	public MaterialSlot Copy()
	{
		if ( !loaded ) return new MaterialSlot( path );
		return new MaterialSlot( handle );
	}

	public void Dispose()
	{
		lock ( this )
		{
			Portable.Handle.Release( handle );
			(handle, loaded) = (IntPtr.Zero, true);
		}
	}
}

internal sealed class PortableDraw
{
	public MaterialSlot Material { get; set; }
	public PrimitiveKind Primitive { get; set; } = PrimitiveKind.Triangles;
	public int SceneObject { get; init; }
	public int StartIndex { get; set; }
	public int IndexCount { get; set; }
	public int BaseVertex { get; set; }
	public int VertexCount { get; set; }
	public float UvDensity { get; set; }
	public MeshDrawFlags Flags { get; init; }
}

/// <summary>
/// A mesh's draws and bounds. Its vertices are the engine's, or in the file, which the renderer reads.
/// </summary>
internal sealed class PortableMesh : IDisposable
{
	public string Name { get; init; }
	public Vector3 Mins { get; set; }
	public Vector3 Maxs { get; set; }
	public List<PortableDraw> Draws { get; init; } = [];
	public int BoneCount { get; init; }

	/// <summary>
	/// The names of the flex controllers its morphs follow.
	/// </summary>
	public IReadOnlyList<string> Flexes { get; set; } = [];

	/// <summary>
	/// A mesh made in code starts with a draw of everything in it, which its first part replaces.
	/// </summary>
	public bool WholeDraw { get; set; }

	public void Dispose()
	{
		foreach ( var draw in Draws ) draw.Material?.Dispose();
	}
}

internal readonly record struct PortableBone( string Name, int Parent, Transform Model, float Radius )
{
	/// <summary>
	/// Where the vertices that follow it are, in its space.
	/// </summary>
	public BBox Bounds { get; init; }
}

internal readonly record struct PortableAttachment( string Name, string Bone, Transform Local )
{
	/// <summary>
	/// The bones it follows, when it's shared between them, with how much of each.
	/// </summary>
	public (string Bone, Transform Local, float Weight)[] Influences { get; init; } = [(Bone, Local, 1)];

	/// <summary>
	/// Where it is, from where the bones are. One that follows none is at the root.
	/// </summary>
	public Transform Place( Transform root, Func<string, Transform?> bone )
	{
		Transform One( string name, Transform local ) => ((string.IsNullOrEmpty( name ) ? null : bone( name )) ?? root).ToWorld( local );
		var place = One( Influences[0].Bone, Influences[0].Local );
		var total = Influences[0].Weight;
		foreach ( var (name, local, weight) in Influences.AsSpan( 1 ) )
		{
			if ( weight <= 0 ) continue;
			total += weight;
			place = Transform.Lerp( place, One( name, local ), weight / total, true );
		}

		return place;
	}
}

/// <summary>
/// A model, from a file or made in code.
/// </summary>
internal sealed class PortableModel : IDisposable
{
	public string Name { get; init; }
	public bool IsProcedural { get; init; }
	public List<(PortableMesh Mesh, ulong Groups, byte Lods)> Meshes { get; init; } = [];

	/// <summary>
	/// The handles of the meshes made in code, which are kept while the model is.
	/// </summary>
	public List<IntPtr> MeshHandles { get; init; } = [];

	public IReadOnlyList<string> MeshGroups { get; init; } = [];
	public ulong DefaultMeshGroups { get; init; } = ulong.MaxValue;
	public IReadOnlyList<BodyGroup> BodyGroups { get; init; } = [];
	public IReadOnlyList<(string Name, List<MaterialSlot> Materials)> MaterialGroups { get; init; } = [];
	public IReadOnlyList<float> LodDistances { get; init; } = [];
	public int LodCount { get; init; }
	public IReadOnlyList<PortableBone> Bones { get; init; } = [];
	public IReadOnlyList<PortableAttachment> Attachments { get; init; } = [];
	public BBox? ViewBounds { get; init; }

	/// <summary>
	/// The flex controllers of all its meshes, once each, with the hashes of their names.
	/// </summary>
	public (string[] Names, uint[] Hashes) Flexes
	{
		get
		{
			if ( flexes.Names is not null ) return flexes;
			string[] names = [.. Meshes.SelectMany( x => x.Mesh.Flexes ).Distinct( StringComparer.OrdinalIgnoreCase )];
			return flexes = (names, [.. names.Select( x => StringToken.FindOrCreate( x ) )]);
		}
	}

	(string[] Names, uint[] Hashes) flexes;

	public string KeyValues { get; init; } = "";

	/// <summary>
	/// What places its helper bones, null for nothing. Each user has its own, since it keeps a pose.
	/// </summary>
	public Animation.BoneConstraints MakeConstraints()
	{
		var made = LazyInitializer.EnsureInitialized( ref constraints, ref hasConstraints, ref constraintsLock, () => Animation.BoneConstraints.For( this ) );
		return made?.Copy();
	}

	Animation.BoneConstraints constraints;
	bool hasConstraints;
	object constraintsLock;

	public IReadOnlyList<string> Sequences { get; init; } = [];

	/// <summary>
	/// The handle of its physics, or null.
	/// </summary>
	public IntPtr Physics { get; init; }

	/// <summary>
	/// The attachments the engine asked for, by index.
	/// </summary>
	public IntPtr[] AttachmentHandles { get; set; }

	public BBox Bounds
	{
		get
		{
			if ( Meshes.Count == 0 ) return ViewBounds ?? default;
			var bounds = new BBox( Meshes[0].Mesh.Mins, Meshes[0].Mesh.Maxs );
			foreach ( var (mesh, _, _) in Meshes ) bounds = bounds.AddBBox( new BBox( mesh.Mins, mesh.Maxs ) );
			return bounds;
		}
	}

	public PortableMesh Mesh( int index ) => (uint)index < (uint)Meshes.Count ? Meshes[index].Mesh : null;
	public PortableDraw Draw( int mesh, int draw ) => Mesh( mesh )?.Draws.ElementAtOrDefault( draw );

	/// <summary>
	/// A draw counted within one of the mesh's scene objects.
	/// </summary>
	public PortableDraw Draw( int mesh, int sceneObject, int draw ) => Mesh( mesh )?.Draws.Where( x => x.SceneObject == sceneObject ).ElementAtOrDefault( draw );

	/// <summary>
	/// Every material its draws use, then the ones only its material groups do, once each.
	/// </summary>
	public MaterialSlot[] Materials()
	{
		if ( materials is not null ) return materials;
		MaterialSlot[] found = [.. Meshes.SelectMany( x => x.Mesh.Draws ).Select( x => x.Material ).Concat( MaterialGroups.SelectMany( x => x.Materials ) ).Where( x => x is not null ).DistinctBy( x => x.Name )];

		// The meshes of a model made in code can still change
		if ( !IsProcedural ) materials = found;
		return found;
	}

	MaterialSlot[] materials;

	public int FindBone( string name )
	{
		for ( var i = 0; i < Bones.Count; i++ )
			if ( string.Equals( Bones[i].Name, name, StringComparison.OrdinalIgnoreCase ) ) return i;
		return -1;
	}

	/// <summary>
	/// A bone's bind pose from its parent.
	/// </summary>
	public Transform ParentSpace( int bone ) => Bones[bone] is { Parent: >= 0 } b ? Bones[b.Parent].Model.ToLocal( b.Model ) : Bones[bone].Model;

	public void Dispose()
	{
		foreach ( var handle in MeshHandles ) Handle.Release( handle );
		if ( !IsProcedural ) foreach ( var (mesh, _, _) in Meshes ) mesh.Dispose();
		foreach ( var (_, slots) in MaterialGroups ) foreach ( var slot in slots ) slot.Dispose();
		foreach ( var attachment in AttachmentHandles ?? [] ) Handle.Release( attachment );
		Handle.Release( Physics );
	}
}
