using Borealis.Source2.Resources;
using Sandbox;

namespace BorealisAndroid;

/// <summary>
/// A compiled skeleton (.skel_c): the bones its clips move, and the pose they have without one.
/// </summary>
internal sealed class AnimationSkeleton
{
	public string[] Bones { get; private init; }
	public int[] Parents { get; private init; }

	/// <summary>
	/// Each bone relative to its parent.
	/// </summary>
	public Transform[] ReferencePose { get; private init; }

	public static AnimationSkeleton Read( byte[] file )
	{
		var data = Data( file );
		return new AnimationSkeleton
		{
			Bones = ((object[])data["m_boneIDs"]).Cast<string>().ToArray(),
			Parents = ((object[])data["m_parentIndices"]).Select( Convert.ToInt32 ).ToArray(),
			ReferencePose = ((object[])data["m_parentSpaceReferencePose"]).Select( x => Pose( (object[])x ) ).ToArray(),
		};
	}

	internal static Dictionary<string, object> Data( byte[] file ) => (Dictionary<string, object>)Kv3.Read( ResourceFile.Read( file ).Block( "DATA" ) );

	/// <summary>
	/// Position, scale, then rotation.
	/// </summary>
	static Transform Pose( object[] values )
	{
		var x = values.Select( Convert.ToSingle ).ToArray();
		return new Transform( new Vector3( x[0], x[1], x[2] ), new Rotation( x[4], x[5], x[6], x[7] ), x[3] );
	}
}

/// <summary>
/// A compiled animation clip (.anim_c). Each frame holds, for each bone in turn, what isn't the same in all of them: the
/// rotation in three 16 bit words, the position in three and the scale in one.
/// </summary>
internal sealed class AnimationClip
{
	/// <summary>
	/// Where a value starts and how far it goes, over the 65535 steps it's stored in.
	/// </summary>
	readonly record struct Range( float Start, float Length )
	{
		public static Range Read( object value ) => value is Dictionary<string, object> x ? new( Convert.ToSingle( x["m_flRangeStart"] ), Convert.ToSingle( x["m_flRangeLength"] ) ) : default;

		public float At( ushort word ) => Start + word / 65535f * Length;
	}

	readonly record struct Track( Range X, Range Y, Range Z, Range Scale, Rotation Rotation, bool TurnsNot, bool MovesNot, bool ScalesNot, int Offset );

	Track[] tracks;
	ushort[] words;
	int[] frames;

	/// <summary>
	/// The path of the skeleton it moves, without the _c.
	/// </summary>
	public string Skeleton { get; private init; }

	public float Duration { get; private init; }
	public int Frames => frames.Length;
	public int Bones => tracks.Length;

	/// <summary>
	/// Added to another pose instead of being one.
	/// </summary>
	public bool Additive { get; private init; }

	public static AnimationClip Read( byte[] file )
	{
		var data = AnimationSkeleton.Data( file );
		return new AnimationClip
		{
			Skeleton = data["m_skeleton"] is Dictionary<string, object> skeleton ? (string)skeleton["Path"] : data["m_skeleton"] as string,
			Duration = Convert.ToSingle( data["m_flDuration"] ),
			Additive = data["m_bIsAdditive"] is true,
			tracks = ((object[])data["m_trackCompressionSettings"]).Cast<Dictionary<string, object>>().Select( ReadTrack ).ToArray(),
			words = data["m_compressedPoseData"] is byte[] bytes ? System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>( bytes ).ToArray() : ((object[])data["m_compressedPoseData"]).Select( Convert.ToUInt16 ).ToArray(),
			frames = ((object[])data["m_compressedPoseOffsets"]).Select( Convert.ToInt32 ).ToArray(),
		};
	}

	static Track ReadTrack( Dictionary<string, object> track )
	{
		var rotation = ((object[])track["m_constantRotation"]).Select( Convert.ToSingle ).ToArray();
		return new Track( Range.Read( track["m_translationRangeX"] ), Range.Read( track["m_translationRangeY"] ), Range.Read( track["m_translationRangeZ"] ), Range.Read( track["m_scaleRange"] ),
			new Rotation( rotation[0], rotation[1], rotation[2], rotation[3] ), track["m_bIsRotationStatic"] is true, track["m_bIsTranslationStatic"] is true, track["m_bIsScaleStatic"] is true, Convert.ToInt32( track["m_nTrackReadOffset"] ) );
	}

	/// <summary>
	/// Each bone relative to its parent, <paramref name="time"/> seconds in. Between two frames it's between their poses.
	/// </summary>
	public void Sample( float time, bool loop, Span<Transform> pose )
	{
		var length = Math.Max( Duration, 0.0001f );
		time = loop ? time - MathF.Floor( time / length ) * length : Math.Clamp( time, 0, length );
		var at = time / length * (Frames - 1);
		var frame = Math.Clamp( (int)at, 0, Math.Max( Frames - 2, 0 ) );
		var next = Math.Min( frame + 1, Frames - 1 );
		for ( int i = 0; i < tracks.Length; i++ ) pose[i] = Transform.Lerp( At( i, frame ), At( i, next ), at - frame, true );
	}

	/// <summary>
	/// A bone as it is in a frame.
	/// </summary>
	public Transform At( int bone, int frame )
	{
		ref readonly var track = ref tracks[bone];
		var from = words.AsSpan( frames[frame] + track.Offset );
		var rotation = track.Rotation;
		if ( !track.TurnsNot )
		{
			rotation = Unpack( from[0], from[1], from[2] );
			from = from[3..];
		}

		var position = new Vector3( track.X.Start, track.Y.Start, track.Z.Start );
		if ( !track.MovesNot )
		{
			position = new Vector3( track.X.At( from[0] ), track.Y.At( from[1] ), track.Z.At( from[2] ) );
			from = from[3..];
		}

		return new Transform( position, rotation, track.ScalesNot ? track.Scale.Start : track.Scale.At( from[0] ) );
	}

	/// <summary>
	/// The three smallest parts of a quaternion in 15 bits each. The top bits of the first two words say which is left out:
	/// it's what makes the length one, and never negative.
	/// </summary>
	static Rotation Unpack( ushort first, ushort second, ushort third )
	{
		const float most = 0.70710678f, step = 2 * most / 0x7FFF;
		var (a, b, c) = ((first & 0x7FFF) * step - most, (second & 0x7FFF) * step - most, (third & 0x7FFF) * step - most);
		var largest = MathF.Sqrt( Math.Max( 0, 1 - a * a - b * b - c * c ) );
		return ((first >> 14 & 2) | second >> 15) switch
		{
			0 => new Rotation( largest, a, b, c ),
			1 => new Rotation( a, largest, b, c ),
			2 => new Rotation( a, b, largest, c ),
			_ => new Rotation( a, b, c, largest ),
		};
	}
}
