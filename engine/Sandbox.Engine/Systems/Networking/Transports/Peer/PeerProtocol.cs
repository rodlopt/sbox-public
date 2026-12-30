using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Sandbox.Network;

/// <summary>
/// What a datagram between players, or between a player and a lobby server, is. All but <see cref="Data"/> go on with
/// <see cref="PeerProtocol.Magic"/>.
/// </summary>
internal enum PeerDatagram : byte
{
	/// <summary>Player to player: what a session's keys are made of, see <see cref="PeerSession"/>.</summary>
	Hello = 0x41,
	/// <summary>Player to player, encrypted.</summary>
	Data,
	/// <summary>To the whole local network or a lobby server: which lobbies are there?</summary>
	Find,
	/// <summary>The answer, one for each lobby. An owner also tells a lobby server and the players it knows about its own with it.</summary>
	Lobby,
	/// <summary>Player to server: I'm here. Sent again and again to stay known.</summary>
	Enter,
	/// <summary>Server to a player it doesn't know at this address: prove who you are.</summary>
	Challenge,
	/// <summary>The challenge, signed.</summary>
	Prove,
	/// <summary>Server to player: I know you, and this is your address from here.</summary>
	Entered,
	/// <summary>Player to server: tell this player and me how to reach each other.</summary>
	Introduce,
	/// <summary>Server to both.</summary>
	Meet,
	/// <summary>Player to server: pass the rest on to this player.</summary>
	Relay,
	/// <summary>Server to player: the rest is from this player.</summary>
	Relayed,
	/// <summary>Owner to server and the players it knows: the lobby is gone.</summary>
	Withdraw,
	/// <summary>Player to player: nothing, but a router lets the other's through after it.</summary>
	Knock,
}

/// <summary>
/// What players without Steam, and the lobby server (Launcher/LobbyServer), have to agree on.
/// </summary>
internal static class PeerProtocol
{
	/// <summary>
	/// Goes with every change that older versions can't read.
	/// </summary>
	public const uint Magic = 0x31505853;

	/// <summary>
	/// The biggest datagram, which passes everywhere without being cut up.
	/// </summary>
	public const int MaxDatagram = 1200;

	/// <summary>
	/// What <see cref="PeerDatagram.Relay"/> adds to another datagram: its own header and the player.
	/// </summary>
	public const int RelayHeader = HeaderSize + sizeof( ulong );

	public const int HeaderSize = 1 + sizeof( uint );

	/// <summary>
	/// Players listen on the first of these ports that's free, so that others on the local network find them.
	/// </summary>
	public const int FirstPort = 27120;
	public const int Ports = 4;

	public const int ServerPort = 27119;

	/// <summary>
	/// A question is at least this big. The answer isn't bigger, so nobody can have it sent to someone else to flood them.
	/// </summary>
	public const int QuestionSize = 1100;

	/// <summary>
	/// The size of a public key: a point on P-256, without the byte that says so.
	/// </summary>
	public const int KeySize = 64;

	/// <summary>
	/// Where the ids of players without Steam start: the engine takes them as no account of Steam's.
	/// </summary>
	const ulong Players = 0x0140_0000_0000_0000;

	/// <summary>
	/// As Steam has it, so that an id says it's a lobby.
	/// </summary>
	const ulong Lobbies = 0x0180_0000_0000_0000;

	const ulong RandomPart = 0x0000_FFFF_FFFF_FFFF;

	/// <summary>
	/// A player's id comes from their key, so nobody else can have it.
	/// </summary>
	public static ulong IdOf( ReadOnlySpan<byte> publicKey ) => Players | (BinaryPrimitives.ReadUInt64LittleEndian( SHA256.HashData( publicKey ) ) & RandomPart);

	public static ulong NewLobbyId() => Lobbies | (BinaryPrimitives.ReadUInt64LittleEndian( RandomNumberGenerator.GetBytes( 8 ) ) & RandomPart);

	/// <summary>
	/// What a player signs to prove a lobby server who they are.
	/// </summary>
	public static byte[] ToSign( ReadOnlySpan<byte> challenge ) => [.. "sbox lobby server"u8, .. challenge];

	public static BinaryWriter Write( PeerDatagram kind )
	{
		var writer = new BinaryWriter( new MemoryStream( 256 ), Encoding.UTF8 );
		writer.Write( (byte)kind );
		writer.Write( Magic );
		return writer;
	}

	public static byte[] Done( this BinaryWriter writer, int atLeast = 0 )
	{
		writer.Flush();
		var stream = (MemoryStream)writer.BaseStream;
		if ( stream.Length < atLeast ) stream.SetLength( atLeast );
		return stream.ToArray();
	}

	/// <summary>
	/// Reads what comes after a header.
	/// </summary>
	public static BinaryReader Read( ReadOnlySpan<byte> datagram ) => new( new MemoryStream( datagram[HeaderSize..].ToArray() ), Encoding.UTF8 );

	public static bool HasHeader( ReadOnlySpan<byte> datagram ) => datagram.Length >= HeaderSize && BinaryPrimitives.ReadUInt32LittleEndian( datagram[1..] ) == Magic;

	public static void Write( this BinaryWriter writer, IPEndPoint address )
	{
		writer.Write( address.Address.MapToIPv4().GetAddressBytes() );
		writer.Write( (ushort)address.Port );
	}

	public static IPEndPoint ReadAddress( this BinaryReader reader )
	{
		var bytes = reader.ReadBytes( 4 );
		if ( bytes.Length < 4 ) throw new EndOfStreamException();
		return new( new IPAddress( bytes ), reader.ReadUInt16() );
	}

	/// <summary>
	/// More than a player has, and few enough that nobody can have us write to many.
	/// </summary>
	public const int MaxAddresses = 6;

	public static void Write( this BinaryWriter writer, IReadOnlyCollection<IPEndPoint> addresses )
	{
		writer.Write( (byte)Math.Min( addresses.Count, MaxAddresses ) );
		foreach ( var address in addresses.Take( MaxAddresses ) ) writer.Write( address );
	}

	public static List<IPEndPoint> ReadAddresses( this BinaryReader reader )
	{
		var count = reader.ReadByte();
		if ( count > MaxAddresses ) throw new InvalidDataException( "Too many addresses" );
		var addresses = new List<IPEndPoint>( count );
		for ( var i = 0; i < count; i++ )
		{
			var address = reader.ReadAddress();
			if ( IsAddress( address ) ) addresses.Add( address );
		}

		return addresses;
	}

	/// <summary>
	/// Whether it can be one computer's.
	/// </summary>
	public static bool IsAddress( IPEndPoint address )
	{
		var first = address.Address.GetAddressBytes()[0];
		return address.Port > 0 && first is > 0 and < 224;
	}

	/// <summary>
	/// What went wrong when someone sends what can't be read.
	/// </summary>
	public static bool IsBadData( Exception e ) => e is IOException or InvalidDataException or ArgumentException or FormatException or CryptographicException;
}

/// <summary>
/// What a lobby tells those who aren't in it.
/// </summary>
internal sealed record PeerLobbyInfo( ulong Id, ulong Owner, int Members, int MaxMembers, Dictionary<string, string> Data )
{
	/// <summary>
	/// Where its owner can be reached. Not sent, whoever gets the datagram knows.
	/// </summary>
	public List<IPEndPoint> Addresses { get; } = new();

	/// <summary>
	/// How long the answer took in ms, or -1 when it didn't come from its owner.
	/// </summary>
	public int Ping { get; set; } = -1;

	// The rest is left out when there's no room for it
	static readonly string[] First = ["lobby_type", "game", "protocol", "name", "map", "hdn", "pw", "api", "dev", "access_level", "revision"];

	const int MaxDataSize = 900;

	public bool IsListed => Data.GetValueOrDefault( "access_level", "Public" ) == "Public";

	public void Write( BinaryWriter writer )
	{
		writer.Write( Id );
		writer.Write( Owner );
		writer.Write( (ushort)Math.Clamp( Members, 0, ushort.MaxValue ) );
		writer.Write( (ushort)Math.Clamp( MaxMembers, 0, ushort.MaxValue ) );

		var size = 0;
		foreach ( var (key, value) in Data.OrderBy( x => Array.IndexOf( First, x.Key ) is >= 0 and var i ? i : First.Length ).ThenBy( x => x.Key, StringComparer.Ordinal ) )
		{
			var entry = Encoding.UTF8.GetByteCount( key ) + Encoding.UTF8.GetByteCount( value ) + 5;
			if ( size + entry > MaxDataSize ) continue;
			size += entry;
			writer.Write( true );
			writer.Write( key );
			writer.Write( value );
		}

		writer.Write( false );
	}

	public static PeerLobbyInfo Read( BinaryReader reader )
	{
		var info = new PeerLobbyInfo( reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt16(), reader.ReadUInt16(), new( StringComparer.OrdinalIgnoreCase ) );
		while ( reader.ReadBoolean() ) info.Data[reader.ReadString()] = reader.ReadString();
		return info;
	}
}
