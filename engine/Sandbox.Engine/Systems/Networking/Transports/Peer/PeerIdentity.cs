using System.IO;
using System.Security.Cryptography;

namespace Sandbox.Network;

/// <summary>
/// Who a player without Steam is: a key only they have. Others know them by an id made from its public half
/// (<see cref="PeerProtocol.IdOf"/>), so whoever has the id has proved it by the time a session works.
/// </summary>
internal sealed class PeerIdentity : IDisposable
{
	readonly ECDiffieHellman key;
	readonly ECDsa signer;

	public byte[] PublicKey { get; }
	public ulong Id { get; }

	PeerIdentity( ECDiffieHellman key )
	{
		this.key = key;
		var parameters = key.ExportParameters( true );
		signer = ECDsa.Create( parameters );
		PublicKey = PublicKeyOf( parameters );
		Id = PeerProtocol.IdOf( PublicKey );
	}

	public static PeerIdentity Create() => new( NewKey() );

	/// <summary>
	/// The one in the file, which is made the first time: a player keeps their id as long as they keep the file.
	/// </summary>
	public static PeerIdentity Load( string file )
	{
		if ( File.Exists( file ) )
		{
			var saved = ECDiffieHellman.Create();
			try
			{
				saved.ImportPkcs8PrivateKey( File.ReadAllBytes( file ), out _ );
				return new( saved );
			}
			catch ( CryptographicException e )
			{
				saved.Dispose();
				Log.Warning( e, "The player's key can't be read, so they get another one" );
			}
		}

		var made = NewKey();
		Directory.CreateDirectory( Path.GetDirectoryName( file ) );
		File.WriteAllBytes( file, made.ExportPkcs8PrivateKey() );
		return new( made );
	}

	public static ECDiffieHellman NewKey() => ECDiffieHellman.Create( ECCurve.NamedCurves.nistP256 );

	public byte[] Sign( byte[] data ) => signer.SignData( data, HashAlgorithmName.SHA256 );

	/// <summary>
	/// What only the two who have these keys can work out.
	/// </summary>
	public byte[] SecretWith( ECDiffieHellmanPublicKey other ) => key.DeriveKeyFromHash( other, HashAlgorithmName.SHA256 );

	public static byte[] PublicKeyOf( ECParameters parameters ) => [.. parameters.Q.X, .. parameters.Q.Y];

	public static ECParameters ParametersOf( ReadOnlySpan<byte> publicKey ) => new()
	{
		Curve = ECCurve.NamedCurves.nistP256,
		Q = new() { X = publicKey[..32].ToArray(), Y = publicKey[32..PeerProtocol.KeySize].ToArray() }
	};

	public void Dispose()
	{
		key.Dispose();
		signer.Dispose();
	}
}
