using System.Buffers.Binary;

namespace Sandbox.Network;

/// <summary>
/// The reliable bytes on their way to a player, until they say they have them.
/// </summary>
internal sealed class PeerSendStream
{
	/// <summary>
	/// How far ahead of what they have we send, which is what they keep for us at most.
	/// </summary>
	public const int Window = 4 * 1024 * 1024;

	byte[] buffer = new byte[64 * 1024];

	/// <summary>
	/// They have everything before this.
	/// </summary>
	public long Start { get; private set; }

	/// <summary>
	/// Everything before this was sent once.
	/// </summary>
	public long Sent { get; private set; }

	public long End { get; private set; }

	// Sent, but it didn't arrive
	readonly SortedDictionary<long, int> lost = new();

	// They have it, but not what's before it
	readonly SortedDictionary<long, int> arrived = new();

	public bool HasWork => lost.Count > 0 || Sent < End && Sent < Start + Window;

	/// <summary>
	/// Bytes that have to be sent, for the first time or again.
	/// </summary>
	public long Unsent
	{
		get
		{
			var bytes = End - Sent;
			foreach ( var length in lost.Values ) bytes += length;
			return bytes;
		}
	}

	public void Append( ReadOnlySpan<byte> data )
	{
		var length = (int)(End - Start);
		if ( length + data.Length > buffer.Length )
		{
			var bigger = new byte[(int)System.Numerics.BitOperations.RoundUpToPowerOf2( (uint)(length + data.Length) )];
			CopyTo( bigger, length );
			buffer = bigger;
		}

		var at = (int)(End & (buffer.Length - 1));
		var first = Math.Min( data.Length, buffer.Length - at );
		data[..first].CopyTo( buffer.AsSpan( at ) );
		data[first..].CopyTo( buffer );
		End += data.Length;
	}

	void CopyTo( byte[] to, int length )
	{
		for ( var done = 0; done < length; )
		{
			var (source, target) = ((int)((Start + done) & (buffer.Length - 1)), (int)((Start + done) & (to.Length - 1)));
			var count = Math.Min( length - done, Math.Min( buffer.Length - source, to.Length - target ) );
			buffer.AsSpan( source, count ).CopyTo( to.AsSpan( target ) );
			done += count;
		}
	}

	/// <summary>
	/// The next bytes to send, as many as fit. What was lost goes first.
	/// </summary>
	public int Take( Span<byte> into, out long start )
	{
		int length;
		if ( lost.Count > 0 )
		{
			(start, var size) = lost.First();
			lost.Remove( start );
			length = Math.Min( size, into.Length );
			if ( size > length ) lost[start + length] = size - length;
		}
		else
		{
			start = Sent;
			length = (int)Math.Min( into.Length, Math.Min( End, Start + Window ) - Sent );
			if ( length <= 0 ) return 0;
			Sent += length;
		}

		var at = (int)(start & (buffer.Length - 1));
		var first = Math.Min( length, buffer.Length - at );
		buffer.AsSpan( at, first ).CopyTo( into );
		buffer.AsSpan( 0, length - first ).CopyTo( into[first..] );
		return length;
	}

	public void Lost( long start, int length )
	{
		if ( start + length <= Start ) return;
		if ( start < Start ) (start, length) = (Start, (int)(start + length - Start));
		if ( !lost.TryGetValue( start, out var already ) || already < length ) lost[start] = length;
	}

	public void Arrived( long start, int length )
	{
		if ( start + length <= Start ) return;
		if ( !arrived.TryGetValue( start, out var already ) || already < length ) arrived[start] = length;

		while ( arrived.Count > 0 )
		{
			var (first, size) = arrived.First();
			if ( first > Start ) break;
			arrived.Remove( first );
			Start = Math.Max( Start, first + size );
		}

		while ( lost.Count > 0 && lost.First() is var (gone, count) && gone < Start )
		{
			lost.Remove( gone );
			if ( gone + count > Start ) lost[Start] = (int)(gone + count - Start);
		}
	}
}

/// <summary>
/// Puts the reliable bytes from a player in order, and gives the messages in them.
/// </summary>
internal sealed class PeerReceiveStream( Action<byte, byte[]> received )
{
	/// <summary>
	/// More than the engine or a lobby sends in one message.
	/// </summary>
	public const int MaxMessage = 1024 * 1024;

	/// <summary>
	/// The length of a message and what it's for go before it.
	/// </summary>
	public const int MessageHeader = sizeof( int ) + 1;

	readonly SortedDictionary<long, byte[]> early = new();
	long next;
	int earlyBytes;

	readonly byte[] header = new byte[MessageHeader];
	byte[] message;
	int filled;

	/// <summary>
	/// Returns false when it can't be what a <see cref="PeerSendStream"/> sent.
	/// </summary>
	public bool Add( long start, ReadOnlySpan<byte> data )
	{
		if ( start < 0 || start + data.Length > next + PeerSendStream.Window ) return false;
		if ( start + data.Length <= next ) return true;

		if ( start > next )
		{
			if ( early.TryGetValue( start, out var already ) )
			{
				if ( already.Length >= data.Length ) return true;
				earlyBytes -= already.Length;
			}

			early[start] = data.ToArray();
			earlyBytes += data.Length;

			// Overlaps don't come from splitting what's sent again, not this many
			return earlyBytes <= PeerSendStream.Window * 2;
		}

		if ( !Read( data[(int)(next - start)..] ) ) return false;
		while ( early.Count > 0 && early.First() is var (at, bytes) && at <= next )
		{
			early.Remove( at );
			earlyBytes -= bytes.Length;
			if ( at + bytes.Length > next && !Read( bytes.AsSpan( (int)(next - at) ) ) ) return false;
		}

		return true;
	}

	bool Read( ReadOnlySpan<byte> data )
	{
		next += data.Length;
		while ( data.Length > 0 )
		{
			var target = message is null ? header.AsSpan( filled ) : message.AsSpan( filled );
			var count = Math.Min( target.Length, data.Length );
			data[..count].CopyTo( target );
			data = data[count..];
			filled += count;
			if ( count < target.Length ) return true;

			if ( message is null )
			{
				var length = BinaryPrimitives.ReadInt32LittleEndian( header );
				if ( length is < 0 or > MaxMessage ) return false;
				(message, filled) = (new byte[length], 0);
				if ( length > 0 ) continue;
			}

			var done = message;
			(message, filled) = (null, 0);
			received( header[^1], done );
		}

		return true;
	}
}
