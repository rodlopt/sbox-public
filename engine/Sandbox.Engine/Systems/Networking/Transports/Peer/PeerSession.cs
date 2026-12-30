using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Sandbox.Network;

/// <summary>
/// A way to a player: straight to an address, or through the lobby server.
/// </summary>
internal readonly record struct PeerRoute( IPEndPoint Address, bool Relayed )
{
	/// <summary>
	/// Without the address, for a log that players send to others.
	/// </summary>
	public string Describe()
	{
		if ( Relayed ) return "through the lobby server";
		var bytes = Address.Address.GetAddressBytes();
		var isLocal = bytes[0] is 10 or 127 || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 172 && bytes[1] is >= 16 and < 32;
		return isLocal ? "on this network" : "over the internet";
	}

	public override string ToString() => Relayed ? "the lobby server" : $"{Address}";
}

/// <summary>
/// An encrypted connection to another player over UDP, which carries reliable and unreliable messages. Both send a
/// <see cref="PeerDatagram.Hello"/> to every address the other may have, which is also what opens their routers for each
/// other. The keys come from both players' own keys and two that are made for the session, so a session that works is with
/// who their id says, and what was sent stays secret even if a player's key is found out later. Only used with
/// <see cref="PeerSocket.Sync"/> held.
/// </summary>
internal sealed class PeerSession : IDisposable
{
	public enum Stage
	{
		Connecting,
		Connected,
		/// <summary>Sends what's left and then says goodbye.</summary>
		Leaving,
		Closed
	}

	const int DataHeader = 1 + sizeof( uint ) + sizeof( ulong );
	const int TagSize = 16;

	/// <summary>
	/// What fits in a datagram, with room for the lobby server's header whichever way it goes.
	/// </summary>
	const int MaxContent = PeerProtocol.MaxDatagram - PeerProtocol.RelayHeader - DataHeader - TagSize;

	const int HelloSize = PeerProtocol.HeaderSize + sizeof( uint ) * 2 + sizeof( ulong ) + PeerProtocol.KeySize * 2;

	const long Millisecond = 1000;
	const long Second = 1000 * Millisecond;

	/// <summary>
	/// How long a player who doesn't answer still is one.
	/// </summary>
	public const long Timeout = 12 * Second;
	const long HelloEvery = 250 * Millisecond;
	const long KeepAlive = Second;

	/// <summary>
	/// How long it tries without the lobby server passing things on, and how long it goes on looking for a direct way when it does.
	/// </summary>
	const long DirectOnly = 1500 * Millisecond;
	const long KeepsLooking = 30 * Second;

	enum Frame : byte
	{
		Ping = 1,
		Ack,
		Stream,
		Unreliable,
		Close
	}

	readonly PeerSocket socket;
	readonly ECDiffieHellman ephemeral = PeerIdentity.NewKey();
	readonly byte[] ephemeralKey;
	readonly long created;
	byte[] theirEphemeral;
	AesGcm sending, receiving;

	public ulong Peer { get; }

	/// <summary>
	/// What they put in their datagrams, to say which session they're for.
	/// </summary>
	public uint Index { get; } = BinaryPrimitives.ReadUInt32LittleEndian( RandomNumberGenerator.GetBytes( 4 ) );
	uint theirIndex;

	public Stage State { get; private set; } = Stage.Connecting;

	/// <summary>
	/// Why it's closed.
	/// </summary>
	public string EndReason { get; private set; }

	public PeerRoute? Route { get; private set; }

	public bool HasKeys => theirEphemeral is not null;

	/// <summary>
	/// It takes the place of another session with the same player once it works.
	/// </summary>
	public bool IsReplacement { get; init; }

	/// <summary>
	/// Gets messages: what they're for and what's in them.
	/// </summary>
	public Action<PeerSession, byte, byte[]> Received { get; init; }

	readonly HashSet<IPEndPoint> addresses = new();
	public IReadOnlyCollection<IPEndPoint> Addresses => addresses;

	public PeerSession( PeerSocket socket, ulong peer )
	{
		(this.socket, Peer, created) = (socket, peer, socket.Now);
		ephemeralKey = PeerIdentity.PublicKeyOf( ephemeral.ExportParameters( false ) );
		incoming = new( ( purpose, message ) => Received?.Invoke( this, purpose, message ) );
		heard = created;
	}

	public void AddAddress( IPEndPoint address )
	{
		if ( addresses.Count < PeerProtocol.MaxAddresses * 2 && addresses.Add( address ) ) nextHello = 0;
	}

	// Hello

	long nextHello;
	int hellos;

	byte[] MakeHello()
	{
		var hello = new byte[HelloSize];
		hello[0] = (byte)PeerDatagram.Hello;
		BinaryPrimitives.WriteUInt32LittleEndian( hello.AsSpan( 1 ), PeerProtocol.Magic );
		var at = PeerProtocol.HeaderSize;
		BinaryPrimitives.WriteUInt64LittleEndian( hello.AsSpan( at ), Peer );
		BinaryPrimitives.WriteUInt32LittleEndian( hello.AsSpan( at + 8 ), Index );
		BinaryPrimitives.WriteUInt32LittleEndian( hello.AsSpan( at + 12 ), theirIndex );
		socket.Identity.PublicKey.CopyTo( hello, at + 16 );
		ephemeralKey.CopyTo( hello, at + 16 + PeerProtocol.KeySize );
		return hello;
	}

	/// <summary>
	/// A player's Hello, read. <see cref="Answers"/> is the <see cref="Index"/> of the session they have ours of, or 0.
	/// </summary>
	public readonly record struct Hello( ulong From, uint Index, uint Answers, byte[] Key, byte[] Ephemeral )
	{
		public static Hello? Read( ReadOnlySpan<byte> datagram, ulong to )
		{
			if ( datagram.Length != HelloSize ) return null;
			var body = datagram[PeerProtocol.HeaderSize..];
			if ( BinaryPrimitives.ReadUInt64LittleEndian( body ) != to ) return null;
			var key = body.Slice( 16, PeerProtocol.KeySize ).ToArray();
			return new( PeerProtocol.IdOf( key ), BinaryPrimitives.ReadUInt32LittleEndian( body[8..] ), BinaryPrimitives.ReadUInt32LittleEndian( body[12..] ), key, body[(16 + PeerProtocol.KeySize)..].ToArray() );
		}
	}

	public bool IsWith( in Hello hello ) => theirEphemeral is not null && theirEphemeral.AsSpan().SequenceEqual( hello.Ephemeral );

	/// <summary>
	/// Take their half of the keys, if there's none yet, and answer if they haven't got ours.
	/// </summary>
	public void OnHello( in Hello hello, PeerRoute from )
	{
		if ( !from.Relayed ) AddAddress( from.Address );
		if ( theirEphemeral is null )
		{
			MakeKeys( hello );
			Route = from;
			SendDatagram( MakeHello(), from );
			needsPing = true;
		}
		else if ( hello.Answers != Index )
		{
			SendDatagram( MakeHello(), from );
		}
	}

	void MakeKeys( in Hello hello )
	{
		using var theirs = ECDiffieHellman.Create( PeerIdentity.ParametersOf( hello.Key ) );
		using var theirsNow = ECDiffieHellman.Create( PeerIdentity.ParametersOf( hello.Ephemeral ) );
		var mineWithNow = socket.Identity.SecretWith( theirsNow.PublicKey );
		var nowWithTheirs = ephemeral.DeriveKeyFromHash( theirs.PublicKey, HashAlgorithmName.SHA256 );
		var nowWithNow = ephemeral.DeriveKeyFromHash( theirsNow.PublicKey, HashAlgorithmName.SHA256 );

		// Both have to put things in the same order
		var first = socket.Identity.Id < Peer;
		byte[] secret = first ? [.. mineWithNow, .. nowWithTheirs, .. nowWithNow] : [.. nowWithTheirs, .. mineWithNow, .. nowWithNow];
		byte[] mine = [.. socket.Identity.PublicKey, .. ephemeralKey];
		byte[] their = [.. hello.Key, .. hello.Ephemeral];
		byte[] about = [.. "sbox peer 1"u8, .. first ? mine : their, .. first ? their : mine];
		var keys = HKDF.DeriveKey( HashAlgorithmName.SHA256, secret, 64, info: about );
		sending = new( keys.AsSpan( first ? 0 : 32, 32 ), TagSize );
		receiving = new( keys.AsSpan( first ? 32 : 0, 32 ), TagSize );
		(theirEphemeral, theirIndex) = (hello.Ephemeral, hello.Index);
	}

	// Sending

	readonly PeerSendStream outgoing = new();
	readonly Queue<(uint Id, byte[] Data, bool Discard)> unreliable = new();
	int unreliableBytes, unreliableFragment;
	uint nextUnreliable;

	/// <summary>
	/// An unreliable message is cut up into these. A big one only arrives when all of them do.
	/// </summary>
	const int FragmentSize = 1080;
	const int FragmentHeader = 1 + sizeof( uint ) + sizeof( ushort ) * 3;
	const int MaxFragments = 512;
	const int MaxUnreliableQueue = 512 * 1024;

	/// <summary>
	/// More waiting than this means that nobody takes it any more.
	/// </summary>
	const int MaxReliableQueue = 128 * 1024 * 1024;

	/// <param name="purpose">What it's for, which <see cref="Received"/> is told.</param>
	/// <param name="lobby">The lobby it's about, whose id comes first in what they get.</param>
	/// <param name="data">The rest of it.</param>
	/// <param name="reliable">Send it again until it arrives, and after everything reliable before it.</param>
	/// <param name="discardOnDelay">Forget an unreliable one that can't go out at once.</param>
	public void Send( byte purpose, ulong lobby, ReadOnlySpan<byte> data, bool reliable, bool discardOnDelay = false )
	{
		if ( State is Stage.Leaving or Stage.Closed ) return;

		var length = sizeof( ulong ) + data.Length;
		if ( !reliable && 1 + length <= FragmentSize * MaxFragments )
		{
			if ( State != Stage.Connected || unreliableBytes + length > MaxUnreliableQueue ) return;
			var message = new byte[1 + length];
			message[0] = purpose;
			BinaryPrimitives.WriteUInt64LittleEndian( message.AsSpan( 1 ), lobby );
			data.CopyTo( message.AsSpan( 1 + sizeof( ulong ) ) );
			unreliable.Enqueue( (nextUnreliable++, message, discardOnDelay) );
			unreliableBytes += message.Length;
			return;
		}

		if ( outgoing.End - outgoing.Start + length > MaxReliableQueue )
		{
			Close( "Too much was waiting to be sent" );
			return;
		}

		Span<byte> header = stackalloc byte[PeerReceiveStream.MessageHeader + sizeof( ulong )];
		BinaryPrimitives.WriteInt32LittleEndian( header, length );
		header[sizeof( int )] = purpose;
		BinaryPrimitives.WriteUInt64LittleEndian( header[PeerReceiveStream.MessageHeader..], lobby );
		outgoing.Append( header );
		outgoing.Append( data );
	}

	struct Sent
	{
		public long Time;
		public long Start;
		public int Length;
		public int Size;

		/// <summary>
		/// They answer it, so it's gone when they don't.
		/// </summary>
		public bool Counts;
		public bool Done;
	}

	// Those from firstSent on, until all before are done
	Sent[] sent = new Sent[256];
	ulong firstSent, nextNumber;
	ulong recoveryUntil;
	int inFlight;
	long lastCounted;

	// Since when they could have said that something arrived
	long waitingSince;
	int probes;

	// How much can be on its way, and how fast it goes out
	const int Datagram = PeerProtocol.MaxDatagram;
	const int LeastWindow = 16 * Datagram;
	double window = 32 * Datagram, slowStartUntil = double.MaxValue;
	double budget = 32 * Datagram;
	long budgetTime;
	bool limited;

	double roundTrip = 100 * Millisecond, variation = 50 * Millisecond;
	bool measured;

	bool needsPing;
	readonly byte[] content = new byte[MaxContent];

	/// <summary>
	/// Send what's due. Called about every millisecond while there's something to do.
	/// </summary>
	public void Update()
	{
		var now = socket.Now;
		if ( State == Stage.Closed ) return;

		if ( now - heard > Timeout )
		{
			Close( State == Stage.Connecting ? HasKeys ? "They stopped answering while connecting" : "No answer from them" : "They stopped answering" );
			return;
		}

		if ( State == Stage.Connecting && now >= nextHello )
		{
			nextHello = now + HelloEvery;
			if ( hellos++ % 4 == 0 ) socket.Introduce( Peer );
			var hello = MakeHello();
			foreach ( var address in addresses ) SendDatagram( hello, new( address, false ) );
			if ( now - created > DirectOnly || addresses.Count == 0 ) SendDatagram( hello, new( null, true ) );
			needsPing |= HasKeys;
		}

		if ( !HasKeys ) return;

		if ( Route is { Relayed: true } && State == Stage.Connected && now - created < KeepsLooking && now >= nextHello )
		{
			// A direct way that opens later is better
			nextHello = now + HelloEvery * 2;
			foreach ( var address in addresses ) SendContent( WritePing(), new( address, false ), 0, 0, false );
		}

		CheckLost( now );

		var speed = window / roundTrip * (window < slowStartUntil ? 2 : 1.25);
		budget = Math.Min( budget + (now - budgetTime) * speed, 24 * Datagram + speed * 4 * Millisecond );
		budgetTime = now;

		var stream = State is Stage.Connected or Stage.Leaving;
		while ( true )
		{
			var size = 0;
			var counts = false;
			var (start, length) = (0L, 0);

			var canSend = stream && budget > 0;
			var hasStream = canSend && inFlight < window && outgoing.HasWork;
			var hasUnreliable = canSend && unreliable.Count > 0 && inFlight < window * 2;
			if ( ackDue > 0 && (now >= ackDue || hasStream || hasUnreliable) ) size = WriteAck( now );

			while ( hasUnreliable && unreliable.Count > 0 && WriteUnreliable( content.AsSpan( size ) ) is > 0 and var written ) (size, counts) = (size + written, true);

			// Not worth a header of its own when there's nearly no room left
			if ( hasStream && content.Length - size > 100 )
			{
				const int header = 1 + sizeof( long ) + sizeof( ushort );
				var target = content.AsSpan( size );
				length = outgoing.Take( target[header..], out start );
				if ( length > 0 )
				{
					target[0] = (byte)Frame.Stream;
					BinaryPrimitives.WriteInt64LittleEndian( target[1..], start );
					BinaryPrimitives.WriteUInt16LittleEndian( target[9..], (ushort)length );
					(size, counts) = (size + header + length, true);
				}
			}

			if ( !counts && (needsPing || now - lastCounted > KeepAlive) && size < content.Length )
			{
				content[size++] = (byte)Frame.Ping;
				counts = true;
			}

			if ( size == 0 ) break;
			if ( counts ) (needsPing, lastCounted) = (false, now);
			SendContent( content.AsSpan( 0, size ), Route.Value, start, length, counts );
		}

		limited = outgoing.HasWork && inFlight >= window * 0.7;

		// What had to go out at once and couldn't
		while ( unreliable.TryPeek( out var waiting ) && waiting.Discard && unreliableFragment == 0 )
		{
			unreliable.Dequeue();
			unreliableBytes -= waiting.Data.Length;
		}

		if ( State == Stage.Leaving && (outgoing.Start == outgoing.End || now > leaveBy) ) Close( goodbye );
	}

	int WriteUnreliable( Span<byte> into )
	{
		var (id, data, _) = unreliable.Peek();
		var count = (data.Length + FragmentSize - 1) / FragmentSize;
		var piece = data.AsSpan( unreliableFragment * FragmentSize );
		if ( piece.Length > FragmentSize ) piece = piece[..FragmentSize];
		if ( into.Length < FragmentHeader + piece.Length ) return 0;

		into[0] = (byte)Frame.Unreliable;
		BinaryPrimitives.WriteUInt32LittleEndian( into[1..], id );
		BinaryPrimitives.WriteUInt16LittleEndian( into[5..], (ushort)unreliableFragment );
		BinaryPrimitives.WriteUInt16LittleEndian( into[7..], (ushort)count );
		BinaryPrimitives.WriteUInt16LittleEndian( into[9..], (ushort)piece.Length );
		piece.CopyTo( into[FragmentHeader..] );

		if ( ++unreliableFragment == count )
		{
			unreliable.Dequeue();
			(unreliableFragment, unreliableBytes) = (0, unreliableBytes - data.Length);
		}

		return FragmentHeader + piece.Length;
	}

	static ReadOnlySpan<byte> WritePing() => [(byte)Frame.Ping];

	void SendContent( ReadOnlySpan<byte> plain, PeerRoute route, long start, int length, bool counts )
	{
		var number = nextNumber++;
		Span<byte> datagram = stackalloc byte[DataHeader + plain.Length + TagSize];
		datagram[0] = (byte)PeerDatagram.Data;
		BinaryPrimitives.WriteUInt32LittleEndian( datagram[1..], theirIndex );
		BinaryPrimitives.WriteUInt64LittleEndian( datagram[5..], number );
		Span<byte> nonce = stackalloc byte[12];
		nonce.Clear();
		BinaryPrimitives.WriteUInt64LittleEndian( nonce[4..], number );
		sending.Encrypt( nonce, plain, datagram.Slice( DataHeader, plain.Length ), datagram[^TagSize..], datagram[..DataHeader] );

		if ( number - firstSent >= (ulong)sent.Length ) GrowSent();
		sent[(int)(number & (ulong)(sent.Length - 1))] = new() { Time = socket.Now, Start = start, Length = length, Size = datagram.Length, Counts = counts, Done = !counts };
		if ( counts )
		{
			if ( inFlight == 0 ) waitingSince = socket.Now;
			inFlight += datagram.Length;
			budget -= datagram.Length;
		}

		outBytes += datagram.Length;
		outPackets++;
		SendDatagram( datagram, route );
	}

	void GrowSent()
	{
		var bigger = new Sent[sent.Length * 2];
		for ( var i = firstSent; i < nextNumber; i++ ) bigger[(int)(i & (ulong)(bigger.Length - 1))] = sent[(int)(i & (ulong)(sent.Length - 1))];
		sent = bigger;
	}

	void SendDatagram( ReadOnlySpan<byte> datagram, PeerRoute route )
	{
		if ( route.Relayed ) socket.Relay( Peer, datagram );
		else socket.Send( datagram, route.Address );
	}

	void CheckLost( long now )
	{
		if ( inFlight == 0 ) return;

		// They say nothing at all: what's oldest goes again, and later each time
		var wait = (long)Math.Clamp( roundTrip + Math.Max( 4 * variation, Millisecond ) + 25 * Millisecond, 30 * Millisecond, Second ) << Math.Min( probes, 3 );
		if ( now - waitingSince < Math.Min( wait, 2 * Second ) ) return;

		waitingSince = now;
		needsPing = true;
		budget = Math.Max( budget, 2 * Datagram );
		var again = 0;
		for ( var i = firstSent; i < nextNumber && again < 2; i++ )
		{
			ref var packet = ref sent[(int)(i & (ulong)(sent.Length - 1))];
			if ( packet.Done ) continue;
			Drop( ref packet, i );
			again++;
		}

		if ( ++probes == 4 ) (slowStartUntil, window) = (Math.Max( window / 2, LeastWindow ), LeastWindow);
	}

	void Drop( ref Sent packet, ulong number )
	{
		packet.Done = true;
		inFlight -= packet.Size;
		lostPackets++;
		if ( packet.Length > 0 ) outgoing.Lost( packet.Start, packet.Length );
	}

	void OnAck( ReadOnlySpan<byte> frame, long now )
	{
		var largest = BinaryPrimitives.ReadUInt64LittleEndian( frame );
		var delay = BinaryPrimitives.ReadUInt32LittleEndian( frame[8..] );
		if ( largest >= nextNumber ) return;

		var acked = 0;
		for ( var i = 0; i <= AckBits; i++ )
		{
			if ( (ulong)i > largest ) break;
			if ( i > 0 && (frame[12 + (i - 1) / 8] & 1 << (i - 1) % 8) == 0 ) continue;
			var number = largest - (ulong)i;
			if ( number < firstSent ) break;
			ref var packet = ref sent[(int)(number & (ulong)(sent.Length - 1))];
			if ( packet.Done )
			{
				// It was given up too soon, but there's no need to send it again if that hasn't happened yet
				if ( packet.Length > 0 ) outgoing.Arrived( packet.Start, packet.Length );
				continue;
			}

			packet.Done = true;
			inFlight -= packet.Size;
			acked += packet.Size;
			if ( packet.Length > 0 ) outgoing.Arrived( packet.Start, packet.Length );
			if ( i == 0 ) Measure( now - packet.Time - Math.Min( delay, (uint)(100 * Millisecond) ) );
		}

		if ( acked > 0 )
		{
			(probes, waitingSince) = (0, now);
			if ( limited )
			{
				if ( window < slowStartUntil ) window += acked;
				else window += 2.0 * Datagram * acked / window;
				window = Math.Min( window, PeerSendStream.Window / 2 );
			}
		}

		// Later ones arrived, so these won't
		var old = now - (long)(Math.Max( roundTrip, latest ) * 1.25 + 4 * Millisecond);
		for ( var i = firstSent; i < largest; i++ )
		{
			ref var packet = ref sent[(int)(i & (ulong)(sent.Length - 1))];
			if ( packet.Done || largest - i < 4 && packet.Time > old ) continue;
			if ( i >= recoveryUntil )
			{
				// Wi-Fi loses some whatever is sent. It's too much when things take longer than they have to, or many are lost
				var (packets, lost) = (outPackets - epoch.Sent, lostPackets - epoch.Lost);
				epoch = (outPackets, lostPackets);
				recoveryUntil = nextNumber;
				var queued = roundTrip - LeastRoundTrip;
				if ( queued > Math.Max( LeastRoundTrip * 0.25, 10 * Millisecond ) || lost > Math.Max( packets, 50 ) * 0.1 )
				{
					window = Math.Max( window * 0.75, LeastWindow );
					slowStartUntil = window;
				}
				else if ( window < slowStartUntil && roundTrip > LeastRoundTrip * 1.1 + Millisecond ) slowStartUntil = window;
			}

			Drop( ref packet, i );
		}

		while ( firstSent < nextNumber && sent[(int)(firstSent & (ulong)(sent.Length - 1))].Done && nextNumber - firstSent > KeptAfterDone ) firstSent++;
	}

	/// <summary>
	/// Packets it remembers after they're done with, in case they arrived after all.
	/// </summary>
	const int KeptAfterDone = 64;

	double latest;

	// What was sent and lost before the window was last looked at
	(long Sent, long Lost) epoch;

	// The least of the last while and of the one before, which is how long the way is with nobody waiting
	double leastNow = double.MaxValue, leastBefore = double.MaxValue;
	long leastSince;
	double LeastRoundTrip => Math.Min( Math.Min( leastNow, leastBefore ), roundTrip );

	void Measure( long time )
	{
		latest = Math.Max( time, Millisecond / 4 );
		if ( socket.Now - leastSince > 10 * Second ) (leastBefore, leastNow, leastSince) = (leastNow, latest, socket.Now);
		else leastNow = Math.Min( leastNow, latest );
		if ( !measured ) (roundTrip, variation, measured) = (latest, latest / 2, true);
		else
		{
			variation += (Math.Abs( latest - roundTrip ) - variation) / 4;
			roundTrip += (latest - roundTrip) / 8;
		}
	}

	// Receiving

	readonly PeerReceiveStream incoming;
	const int AckBits = 128;
	const int AckSize = 1 + sizeof( ulong ) + sizeof( uint ) + AckBits / 8;

	// The last 256 numbers up to the highest one, to know what was here before
	readonly ulong[] seen = new ulong[4];
	ulong highest;
	bool any;
	long highestTime;
	long heard;
	long ackDue;
	int toAck;

	bool WasSeen( ulong number )
	{
		if ( !any || number > highest ) return false;
		var back = highest - number;
		return back >= 256 || (seen[back / 64] & 1ul << (int)(back % 64)) != 0;
	}

	void See( ulong number )
	{
		if ( !any || number > highest )
		{
			var shift = any ? number - highest : 256;
			if ( shift >= 256 ) Array.Clear( seen );
			else
			{
				for ( ; shift >= 64; shift -= 64 ) (seen[3], seen[2], seen[1], seen[0]) = (seen[2], seen[1], seen[0], 0);
				if ( shift > 0 )
				{
					for ( var i = 3; i > 0; i-- ) seen[i] = seen[i] << (int)shift | seen[i - 1] >> (int)(64 - shift);
					seen[0] <<= (int)shift;
				}
			}

			(highest, any, highestTime) = (number, true, socket.Now);
			seen[0] |= 1;
			return;
		}

		var back = highest - number;
		seen[back / 64] |= 1ul << (int)(back % 64);
	}

	int WriteAck( long now )
	{
		content[0] = (byte)Frame.Ack;
		BinaryPrimitives.WriteUInt64LittleEndian( content.AsSpan( 1 ), highest );
		BinaryPrimitives.WriteUInt32LittleEndian( content.AsSpan( 9 ), (uint)Math.Clamp( now - highestTime, 0, uint.MaxValue ) );
		for ( var i = 0; i < AckBits / 64; i++ ) BinaryPrimitives.WriteUInt64LittleEndian( content.AsSpan( 13 + i * 8 ), seen[i] >> 1 | seen[i + 1] << 63 );
		(ackDue, toAck) = (0, 0);
		return AckSize;
	}

	/// <summary>
	/// An encrypted datagram for this session. Returns false if it isn't from them.
	/// </summary>
	public bool OnData( ReadOnlySpan<byte> datagram, PeerRoute from )
	{
		if ( receiving is null || State == Stage.Closed || datagram.Length < DataHeader + TagSize || datagram.Length > PeerProtocol.MaxDatagram ) return false;
		var number = BinaryPrimitives.ReadUInt64LittleEndian( datagram[5..] );
		if ( WasSeen( number ) ) return false;

		Span<byte> nonce = stackalloc byte[12];
		nonce.Clear();
		BinaryPrimitives.WriteUInt64LittleEndian( nonce[4..], number );
		Span<byte> plain = stackalloc byte[datagram.Length - DataHeader - TagSize];
		try
		{
			receiving.Decrypt( nonce, datagram[DataHeader..^TagSize], datagram[^TagSize..], plain, datagram[..DataHeader] );
		}
		catch ( CryptographicException )
		{
			return false;
		}

		var now = socket.Now;
		var newest = !any || number > highest;
		See( number );
		heard = now;
		inBytes += datagram.Length;
		inPackets++;

		// Their address can change, but one that works directly isn't left for the server
		if ( Route is not { } route || newest && route != from && (!from.Relayed || route.Relayed || now - directHeard > 3 * Second) )
		{
			if ( State == Stage.Connected ) Log.Info( $"Player {Peer} is reached {from.Describe()} now" );
			Route = from;
		}

		if ( !from.Relayed ) directHeard = now;
		if ( State == Stage.Connecting )
		{
			State = Stage.Connected;
			socket.OnConnected( this );
		}

		if ( !ReadFrames( plain, now ) ) Close( "They sent what can't be read" );
		return true;
	}

	long directHeard;

	bool ReadFrames( ReadOnlySpan<byte> plain, long now )
	{
		var counts = false;
		while ( plain.Length > 0 && State != Stage.Closed )
		{
			switch ( (Frame)plain[0] )
			{
				case Frame.Ping:
					counts = true;
					plain = plain[1..];
					break;

				case Frame.Ack when plain.Length >= AckSize:
					OnAck( plain[1..], now );
					plain = plain[AckSize..];
					break;

				case Frame.Stream when plain.Length >= 11 && plain.Length >= 11 + BinaryPrimitives.ReadUInt16LittleEndian( plain[9..] ):
					counts = true;
					var length = BinaryPrimitives.ReadUInt16LittleEndian( plain[9..] );
					if ( !incoming.Add( BinaryPrimitives.ReadInt64LittleEndian( plain[1..] ), plain.Slice( 11, length ) ) ) return false;
					plain = plain[(11 + length)..];
					break;

				case Frame.Unreliable when plain.Length >= FragmentHeader && plain.Length >= FragmentHeader + BinaryPrimitives.ReadUInt16LittleEndian( plain[9..] ):
					counts = true;
					var size = BinaryPrimitives.ReadUInt16LittleEndian( plain[9..] );
					if ( !AddFragment( BinaryPrimitives.ReadUInt32LittleEndian( plain[1..] ), BinaryPrimitives.ReadUInt16LittleEndian( plain[5..] ), BinaryPrimitives.ReadUInt16LittleEndian( plain[7..] ), plain.Slice( FragmentHeader, size ) ) ) return false;
					plain = plain[(FragmentHeader + size)..];
					break;

				case Frame.Close:
					End( Encoding.UTF8.GetString( plain[1..Math.Min( plain.Length, 200 )] ) );
					return true;

				default:
					return false;
			}
		}

		if ( counts )
		{
			// Every second one at once, so that a sender in a hurry hears about it. Otherwise a little later, with what else there is to say
			if ( ++toAck >= 2 ) ackDue = now;
			else if ( ackDue == 0 ) ackDue = now + 5 * Millisecond;
			if ( toAck >= 24 ) Update();
		}

		return true;
	}

	sealed class Partial
	{
		public byte[][] Pieces;
		public int Count;
	}

	readonly SortedDictionary<uint, Partial> partial = new();

	bool AddFragment( uint id, int index, int count, ReadOnlySpan<byte> data )
	{
		if ( count is 0 or > MaxFragments || index >= count || data.Length > FragmentSize || data.Length == 0 ) return false;
		if ( count == 1 )
		{
			Received?.Invoke( this, data[0], data[1..].ToArray() );
			return true;
		}

		if ( !partial.TryGetValue( id, out var message ) )
		{
			// The oldest ones lost a piece
			while ( partial.Count >= 8 ) partial.Remove( partial.First().Key );
			partial[id] = message = new() { Pieces = new byte[count][] };
		}

		if ( message.Pieces.Length != count ) return false;
		if ( message.Pieces[index] is not null ) return true;
		message.Pieces[index] = data.ToArray();
		if ( ++message.Count < count ) return true;

		partial.Remove( id );
		var whole = message.Pieces.SelectMany( x => x ).ToArray();
		Received?.Invoke( this, whole[0], whole[1..] );
		return true;
	}

	// The end

	string goodbye;
	long leaveBy;

	/// <summary>
	/// Send what's left, and then close.
	/// </summary>
	public void Leave( string reason )
	{
		if ( State is Stage.Leaving or Stage.Closed ) return;
		if ( State == Stage.Connecting )
		{
			Close( reason );
			return;
		}

		(State, goodbye, leaveBy) = (Stage.Leaving, reason, socket.Now + 2 * Second);
	}

	public void Close( string reason )
	{
		if ( State == Stage.Closed ) return;
		if ( HasKeys && Route is { } route )
		{
			// Nobody answers it, so more than once
			byte[] close = [(byte)Frame.Close, .. Encoding.UTF8.GetBytes( reason ?? "" )];
			for ( var i = 0; i < 3; i++ ) SendContent( close, route, 0, 0, false );
		}

		End( reason );
	}

	void End( string reason )
	{
		if ( State == Stage.Closed ) return;
		(State, EndReason) = (Stage.Closed, reason);
		socket.OnEnded( this );
	}

	public void Dispose()
	{
		ephemeral.Dispose();
		sending?.Dispose();
		receiving?.Dispose();
	}

	// Numbers

	long inBytes, outBytes, inPackets, outPackets, lostPackets;
	(long Time, long InBytes, long OutBytes, long InPackets, long OutPackets, long Lost) last;
	ConnectionStats stats;

	/// <summary>
	/// How it's going, over the last second or so.
	/// </summary>
	public ConnectionStats GetStats( string name )
	{
		var now = socket.Now;
		var seconds = (now - last.Time) / (float)Second;
		if ( last.Time == 0 || seconds >= 0.5f )
		{
			var sentPackets = Math.Max( outPackets - last.OutPackets, 1 );
			stats = new( name )
			{
				Ping = (int)(roundTrip / Millisecond),
				InBytesPerSecond = (inBytes - last.InBytes) / seconds,
				OutBytesPerSecond = (outBytes - last.OutBytes) / seconds,
				InPacketsPerSecond = (inPackets - last.InPackets) / seconds,
				OutPacketsPerSecond = (outPackets - last.OutPackets) / seconds,
				ConnectionQuality = Math.Clamp( 1 - (lostPackets - last.Lost) / (float)sentPackets, 0, 1 ),
				RemoteConnectionQuality = Math.Clamp( 1 - (lostPackets - last.Lost) / (float)sentPackets, 0, 1 ),
				SendRateBytesPerSecond = (int)Math.Min( window / roundTrip * Second, int.MaxValue ),
			};
			last = (now, inBytes, outBytes, inPackets, outPackets, lostPackets);
		}

		stats.PendingReliableBytes = (int)Math.Min( outgoing.Unsent, int.MaxValue );
		stats.UnackedReliableBytes = (int)Math.Min( outgoing.End - outgoing.Start - outgoing.Unsent, int.MaxValue );
		return stats;
	}

	/// <summary>
	/// Whether there's something to do soon, so that nobody sleeps meanwhile.
	/// </summary>
	public bool IsBusy => State != Stage.Closed && (inFlight > 0 || ackDue > 0 || outgoing.HasWork || unreliable.Count > 0);

	/// <summary>
	/// The time in microseconds.
	/// </summary>
	public static long Clock => (long)(Stopwatch.GetTimestamp() * (1e6 / Stopwatch.Frequency));
}
