namespace Sandbox.Portable.Animation;

/// <summary>
/// A compiled skeleton (.skel_c): the bones clips and graphs move, the pose they have without one, and its bone masks.
/// </summary>
internal sealed class SkeletonFile
{
	public string Name { get; private init; }
	public Guid Guid { get; private init; }
	public string[] Bones { get; private init; }
	public uint[] Tokens { get; private init; }
	public int[] Parents { get; private init; }

	/// <summary>
	/// Each bone relative to its parent.
	/// </summary>
	public Transform[] Reference { get; private init; }

	/// <summary>
	/// The bones to animate with little detail: this many of the first.
	/// </summary>
	public int LowDetail { get; private init; }

	/// <summary>
	/// The first bone is one the compiler added, that no model has.
	/// </summary>
	public bool AddedRoot { get; private init; }

	public bool IsProp { get; private init; }
	public string[] MaskNames { get; private init; }

	readonly Dictionary<uint, float[]> masks = [];

	public static SkeletonFile Read( string name, byte[] file, Guid guid = default )
	{
		var data = Data.Read( file );
		var bones = data.Texts( "m_boneIDs" );
		var skeleton = new SkeletonFile
		{
			Name = name,
			Guid = guid,
			Bones = bones,
			Tokens = Array.ConvertAll( bones, Data.TokenOf ),
			Parents = data.Ints( "m_parentIndices" ),
			Reference = Array.ConvertAll( data.List( "m_parentSpaceReferencePose" ), Data.TransformOf ),
			LowDetail = data.Int( "m_numBonesToSampleAtLowLOD", bones.Length ),
			AddedRoot = data.Bool( "m_bSyntheticRootBone" ),
			IsProp = data.Bool( "m_bIsPropSkeleton" ),
			MaskNames = Array.ConvertAll( data.Tables( "m_maskDefinitions" ), x => x.Text( "m_ID" ) ),
		};

		foreach ( var mask in data.Tables( "m_maskDefinitions" ) ) skeleton.masks[mask.Token( "m_ID" )] = skeleton.Weights( mask.Table( "m_primaryWeightList" ) );
		return skeleton;
	}

	public int Find( uint bone ) => bone == 0 ? -1 : Array.IndexOf( Tokens, bone );

	/// <summary>
	/// A mask's weight for each bone, or null when there's no such mask.
	/// </summary>
	public float[] Mask( uint name ) => masks.GetValueOrDefault( name );

	// The bones it doesn't name have what the bone they hang from has
	float[] Weights( Data list )
	{
		var weights = new float[Bones.Length];
		Array.Fill( weights, -1 );
		var (names, values) = (list.Tokens( "m_boneIDs" ), list.Floats( "m_weights" ));
		for ( var i = 0; i < names.Length; i++ )
			if ( Find( names[i] ) is var bone and >= 0 ) weights[bone] = values[i];

		for ( var i = 0; i < weights.Length; i++ )
			if ( weights[i] < 0 ) weights[i] = Parents[i] < 0 ? 0 : weights[Parents[i]];
		return weights;
	}
}
