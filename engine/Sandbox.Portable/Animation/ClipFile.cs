using System.Runtime.InteropServices;

namespace Sandbox.Portable.Animation;

/// <summary>
/// A compiled animation clip (.anim_c). Each frame holds, for each bone in turn, what isn't the same in all of them: the
/// rotation in three 16 bit words, the position in three and the scale in one.
/// </summary>
internal sealed class ClipFile
{
	/// <summary>
	/// Where a value starts and how far it goes, over the 65535 steps it's stored in.
	/// </summary>
	readonly record struct Span( float Start, float Length )
	{
		public static Span Read( Data value ) => new( value.Float( "m_flRangeStart" ), value.Float( "m_flRangeLength" ) );
		public float At( ushort word ) => Start + word / 65535f * Length;
	}

	readonly record struct Track( Span X, Span Y, Span Z, Span Scale, Rotation Rotation, bool TurnsNot, bool MovesNot, bool ScalesNot, int Offset );

	/// <summary>
	/// Something that happens in it. Times are parts of its length.
	/// </summary>
	public sealed record Event( string Name, float Start, float Length, Data Values, bool IsFoot );

	Track[] tracks;
	ushort[] words;
	int[] frames;
	Transform[] motion;

	public string Name { get; private init; }
	public Guid Guid { get; private init; }

	/// <summary>
	/// The path of the skeleton it moves.
	/// </summary>
	public string Skeleton { get; private init; }

	public float Duration { get; private init; }
	public int Frames => frames.Length;
	public int Bones => tracks.Length;

	/// <summary>
	/// Added to another pose instead of being one.
	/// </summary>
	public bool Additive { get; private init; }

	public float AverageSpeed { get; private init; }
	public SyncTrack Sync { get; private init; }
	public Event[] Events { get; private init; }

	public static ClipFile Read( string name, byte[] file, Guid guid = default )
	{
		var data = Data.Read( file );
		var raw = data.Values.First( x => x.Key == "m_compressedPoseData" ).Value;
		return new ClipFile
		{
			Name = name,
			Guid = guid,
			Skeleton = data.Resource( "m_skeleton" ),
			Duration = data.Float( "m_flDuration" ),
			Additive = data.Bool( "m_bIsAdditive" ),
			AverageSpeed = data.Table( "m_rootMotion" ).Float( "m_flAverageLinearVelocity" ),
			Sync = SyncTrack.Read( data.Table( "m_syncTrack" ) ),
			Events = Array.ConvertAll( data.Tables( "m_events" ), x => new Event( x.Text( "m_name" ), x.Float( "m_startTime" ), x.Float( "m_duration" ), x.Table( "m_eventData" ), x.Text( "_class" ) == "CFootEvent" ) ),
			tracks = Array.ConvertAll( data.Tables( "m_trackCompressionSettings" ), ReadTrack ),
			words = raw is byte[] bytes ? MemoryMarshal.Cast<byte, ushort>( bytes ).ToArray() : Array.ConvertAll( (object[])raw, Convert.ToUInt16 ),
			frames = data.Ints( "m_compressedPoseOffsets" ),
			motion = Array.ConvertAll( data.Table( "m_rootMotion" ).List( "m_transforms" ), Data.TransformOf ),
		};
	}

	static Track ReadTrack( Data track ) => new( Span.Read( track.Table( "m_translationRangeX" ) ), Span.Read( track.Table( "m_translationRangeY" ) ), Span.Read( track.Table( "m_translationRangeZ" ) ), Span.Read( track.Table( "m_scaleRange" ) ),
		track.Rotation( "m_constantRotation" ), track.Bool( "m_bIsRotationStatic" ), track.Bool( "m_bIsTranslationStatic" ), track.Bool( "m_bIsScaleStatic" ), track.Int( "m_nTrackReadOffset" ) );

	/// <summary>
	/// Each bone relative to its parent, this part of the way through. Between two frames it's between their poses.
	/// </summary>
	public void Sample( float part, Span<Transform> pose )
	{
		var at = Math.Clamp( part, 0, 1 ) * (Frames - 1);
		var frame = Math.Clamp( (int)at, 0, Math.Max( Frames - 2, 0 ) );
		var next = Math.Min( frame + 1, Frames - 1 );
		var between = at - frame;
		for ( var i = 0; i < pose.Length; i++ )
		{
			if ( i >= tracks.Length )
			{
				pose[i] = Transform.Zero;
				continue;
			}

			ref readonly var track = ref tracks[i];
			pose[i] = At( track, frame );
			if ( between > 0 && !(track.TurnsNot && track.MovesNot && track.ScalesNot) ) pose[i] = Pose.Mix( pose[i], At( track, next ), between );
		}
	}

	/// <summary>
	/// How far it takes the character between two times, going around the end if the second is before the first.
	/// </summary>
	public Transform Motion( float from, float to )
	{
		if ( motion.Length < 2 ) return Transform.Zero;
		if ( to >= from ) return MotionAt( from ).ToLocal( MotionAt( to ) );
		var first = MotionAt( from ).ToLocal( motion[^1] );
		return first.ToWorld( motion[0].ToLocal( MotionAt( to ) ) );
	}

	public Transform MotionAt( float part )
	{
		if ( motion.Length == 0 ) return Transform.Zero;
		var at = Math.Clamp( part, 0, 1 ) * (motion.Length - 1);
		var frame = Math.Clamp( (int)at, 0, Math.Max( motion.Length - 2, 0 ) );
		return Pose.Mix( motion[frame], motion[Math.Min( frame + 1, motion.Length - 1 )], at - frame );
	}

	Transform At( in Track track, int frame )
	{
		var from = words.AsSpan( Math.Min( frames[frame] + track.Offset, words.Length ) );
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
