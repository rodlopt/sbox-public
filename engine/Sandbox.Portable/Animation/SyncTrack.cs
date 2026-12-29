namespace Sandbox.Portable.Animation;

/// <summary>
/// A time as an event of a sync track and how far through it, which means the same in clips of different lengths.
/// </summary>
internal readonly record struct SyncTime( int Event, float Part );

/// <summary>
/// The span of time something synchronized plays this frame.
/// </summary>
internal readonly record struct SyncRange( SyncTime From, SyncTime To );

/// <summary>
/// The events that line clips up while they're blended, like steps. Most have none, which is one event as long as they are.
/// </summary>
internal sealed class SyncTrack
{
	public static readonly SyncTrack None = new() { ids = [0], starts = [0], lengths = [1] };

	uint[] ids;
	float[] starts, lengths;
	int offset;

	public int Count => ids.Length;

	public static SyncTrack Read( Data data )
	{
		var events = data.Tables( "m_syncEvents" );
		if ( events.Length == 0 ) return None;
		var starts = Array.ConvertAll( events, x => Part( x, "m_startTime" ) );
		return new SyncTrack
		{
			ids = Array.ConvertAll( events, x => x.Token( "m_ID" ) ),
			starts = starts,
			// The last goes on until the first comes round again
			lengths = Array.ConvertAll( Enumerable.Range( 0, events.Length ).ToArray(), i => (i + 1 < starts.Length ? starts[i + 1] : 1 + starts[0]) - starts[i] ),
			offset = data.Int( "m_nStartEventOffset" ),
		};
	}

	static float Part( Data data, string key ) => data.Table( key ) is var table && table.Has( "m_flValue" ) ? table.Float( "m_flValue" ) : data.Float( key );

	int Wrap( int index ) => ((index % Count) + Count) % Count;

	public SyncTime TimeAt( float part )
	{
		part = Math.Clamp( part, 0, 1 );
		if ( part < starts[0] ) part++;
		var i = Count - 1;
		while ( i > 0 && starts[i] > part ) i--;
		return new SyncTime( Wrap( i - offset ), lengths[i] > 0 ? Math.Clamp( (part - starts[i]) / lengths[i], 0, 1 ) : 0 );
	}

	public float PartAt( SyncTime time, int extraOffset = 0 )
	{
		var i = Wrap( time.Event + offset + extraOffset );
		var part = starts[i] + lengths[i] * time.Part;
		return Math.Clamp( part > 1 + 1e-6f ? part - 1 : part, 0, 1 );
	}

	/// <summary>
	/// What two play to together. Each goes round as often as it takes for their events to line up.
	/// </summary>
	public static SyncTrack Mix( SyncTrack a, SyncTrack b, float weight, ref SyncTrack kept )
	{
		if ( weight <= 0 || ReferenceEquals( a, b ) || (a.Count == 1 && b.Count == 1) ) return a;
		if ( weight >= 1 ) return b;

		var count = Together( a.Count, b.Count );
		if ( kept is null || kept.Count != count ) kept = new SyncTrack { ids = new uint[count], starts = new float[count], lengths = new float[count] };
		var start = 0f;
		for ( var i = 0; i < count; i++ )
		{
			var (x, y) = (a.Wrap( i + a.offset ), b.Wrap( i + b.offset ));
			kept.ids[i] = weight <= 0.5f ? a.ids[x] : b.ids[y];
			kept.starts[i] = start;
			kept.lengths[i] = MathX.Lerp( a.lengths[x] * a.Count / count, b.lengths[y] * b.Count / count, weight );
			start += kept.lengths[i];
		}

		return kept;
	}

	/// <summary>
	/// How long they take together.
	/// </summary>
	public static float Length( float a, float b, SyncTrack trackA, SyncTrack trackB, SyncTrack together, float weight )
		=> MathX.Lerp( a * together.Count / trackA.Count, b * together.Count / trackB.Count, Math.Clamp( weight, 0, 1 ) );

	static int Together( int a, int b )
	{
		var (x, y) = (a, b);
		while ( y != 0 ) (x, y) = (y, x % y);
		return a / x * b;
	}
}
