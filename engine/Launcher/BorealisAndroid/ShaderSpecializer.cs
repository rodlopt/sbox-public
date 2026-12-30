using Borealis.Vulkan;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BorealisAndroid;

/// <summary>
/// Builds pipelines' constants into their shaders and takes out what they switch off, before the driver compiles them
/// (<see cref="DeviceOptions.SpecializeShader"/>). The Quest 2's driver takes minutes over a surface's whole shader, and says
/// nothing of why it can't compile one, so there are other ways to try. Results are kept in a folder for the next run.
/// </summary>
internal sealed unsafe class ShaderSpecializer
{
	const string Library = "spirv_specialize";

	/// <summary>
	/// Change when what's made does, to not use what the last one made.
	/// </summary>
	const int Version = 8;

	/// <summary>
	/// The surface shaders' constant for what to leave out (kMobileOff, Shaders/mobile-shaders.patch).
	/// </summary>
	const uint PartsOff = 65600;

	enum Way
	{
		Optimized,

		/// <summary>Optimized, without saying which texture indices differ between pixels.</summary>
		NoNonUniform,

		/// <summary>Only what the constants switch off is taken out.</summary>
		Trimmed,

		/// <summary>As compiled. The driver takes the constants.</summary>
		Driver
	}

	/// <summary>
	/// What to try in turn: how to make it and which parts of the lighting to leave out.
	/// </summary>
	static readonly (string Name, Way Way, uint Off)[] tries =
	[
		("everything", Way.Optimized, 0),
		("no non-uniform indexing", Way.NoNonUniform, 0),
		("less optimized", Way.Trimmed, 0),
		("no local lights", Way.Optimized, 1),
		("no sun shadow", Way.Optimized, 2),
		("no fog", Way.Optimized, 4),
		("no local lights, sun shadow or fog", Way.Optimized, 7),
		("only light from around", Way.Optimized, 15),
		("no lighting", Way.Optimized, 31),
		("no lighting or non-uniform indexing", Way.NoNonUniform, 31),
		("everything, the driver's way", Way.Driver, 0),
	];

	readonly string folder;
	readonly Action<string> log;
	readonly Dictionary<string, int> next = new();
	readonly Dictionary<(string Key, int Thread), int> asked = new();
	volatile bool broken;

	/// <summary>
	/// Parts of the lighting to leave out of every surface made from here on (<see cref="PartsOff"/>), on top of what the
	/// driver can't take. For a device made after it's set, as pipelines are kept by what they're made from.
	/// </summary>
	public uint LeaveOut { get; set; }

	public ShaderSpecializer( string folder, Action<string> log )
	{
		(this.folder, this.log) = (folder, log);
		Directory.CreateDirectory( folder );
	}

	/// <summary>
	/// The shader for those constants, null to leave it to the driver, or nothing when it's out of ways to make one the driver
	/// takes. Starts at the way that worked last time.
	/// </summary>
	public byte[] Specialize( byte[] spirv, SpecializationConstant[] constants, int failed )
	{
		if ( broken ) return failed == 0 ? null : [];

		try
		{
			var pixel = IsPixelShader( spirv );
			using var hash = IncrementalHash.CreateHash( HashAlgorithmName.SHA256 );
			hash.AppendData( BitConverter.GetBytes( Version ) );
			hash.AppendData( spirv );
			hash.AppendData( MemoryMarshal.AsBytes<SpecializationConstant>( constants ) );
			var key = Convert.ToHexString( hash.GetHashAndReset() )[..32];

			// Other stages have no lighting to leave out
			var at = pixel ? NextTry( key, failed ) : failed;
			if ( at >= tries.Length ) return [];
			var (name, way, off) = tries[at];
			off = pixel ? off | LeaveOut : 0;
			if ( pixel && at > 0 ) log( $"Shader {key[..8]}, try {at + 1}: {name}" );
			if ( way == Way.Driver && LeaveOut == 0 ) return null;

			var path = Path.Combine( folder, $"{key}.{way}.{off}" );
			if ( Read( path ) is { } kept ) return kept;

			var start = Stopwatch.GetTimestamp();
			var made = Run( spirv, off == 0 ? constants : [.. constants, new SpecializationConstant( PartsOff, off )], way == Way.Trimmed ? 0 : 1 );
			if ( pixel && way != Way.Trimmed && made is not null && WithoutTurns( made ) is { } straight ) made = Run( straight, [], 1 ) ?? made;
			if ( way == Way.NoNonUniform && made is not null ) made = WithoutNonUniform( made );
			if ( pixel && way != Way.Trimmed && made is not null ) made = HalfPrecision.Mark( made );
			if ( !pixel && made is not null ) made = WithSamePositions( made );
			log( $"Shader {key[..8]}: {spirv.Length / 1024.0:0.0} KB, {(made is null ? "couldn't be specialized" : $"{made.Length / 1024.0:0.0} KB specialized")} in {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.0} s" );
			if ( made is null ) return null;

			Write( path, made );
			return made;
		}
		catch ( Exception e ) when ( e is DllNotFoundException or EntryPointNotFoundException )
		{
			broken = true;
			log( $"Shaders aren't specialized: {e.Message}" );
			return null;
		}
	}

	/// <summary>
	/// The first of the ways that hasn't failed for this shader, from the one that worked in the last run. Pipelines that share
	/// a shader are made on threads of their own, each from its first try to its last.
	/// </summary>
	int NextTry( string key, int failed )
	{
		var path = Path.Combine( folder, $"{key}.try" );
		var thread = (key, Environment.CurrentManagedThreadId);
		lock ( next )
		{
			if ( !next.TryGetValue( key, out var at ) ) at = Read( path ) is { } kept && int.TryParse( kept, out var last ) && last < tries.Length ? last : 0;
			if ( failed > 0 && asked[thread] >= at )
			{
				at = asked[thread] + 1;
				Write( path, Encoding.UTF8.GetBytes( $"{at}" ) );
			}

			next[key] = asked[thread] = at;
			return at;
		}
	}

	static byte[] Read( string path )
	{
		try
		{
			return File.Exists( path ) ? File.ReadAllBytes( path ) : null;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return null;
		}
	}

	// Threads can make the same one at once, and the app can be closed half way through writing. It's only to save time, so one
	// that can't be written is made again
	static void Write( string path, byte[] data )
	{
		try
		{
			var temporary = $"{path}.{Environment.CurrentManagedThreadId}";
			File.WriteAllBytes( temporary, data );
			File.Move( temporary, path, true );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
		}
	}

	static byte[] Run( byte[] spirv, SpecializationConstant[] constants, int optimize )
	{
		var ids = constants.Select( x => x.Id ).ToArray();
		var values = constants.Select( x => x.Value ).ToArray();
		uint* made;
		nuint count;
		fixed ( byte* words = spirv )
		fixed ( uint* i = ids, v = values )
		{
			if ( spirv_specialize( (uint*)words, (nuint)spirv.Length / 4, i, v, constants.Length, optimize, &made, &count ) == 0 ) return null;
		}

		var result = new ReadOnlySpan<byte>( made, checked((int)count * 4) ).ToArray();
		spirv_free( made );
		return result;
	}

	static bool IsPixelShader( byte[] spirv )
	{
		const int opEntryPoint = 15, fragment = 4;
		var words = MemoryMarshal.Cast<byte, uint>( spirv );
		for ( int i = 5; i < words.Length && words[i] >> 16 != 0; i += (int)(words[i] >> 16) )
		{
			if ( (words[i] & 0xffff) == opEntryPoint ) return words[i + 1] == fragment;
		}

		return false;
	}

	/// <summary>
	/// A surface's pixels take turns by material in a loop, which on a PC keeps a wave's pixels to one at a time. A mobile pixel
	/// only asks whether its material is its own, and the optimizer doesn't see that it always is. Null when nothing asks.
	/// </summary>
	static byte[] WithoutTurns( byte[] spirv )
	{
		const int opConstantTrue = 41, opCopyObject = 83, opIEqual = 170, opNop = 1 << 16;
		var words = MemoryMarshal.Cast<byte, uint>( spirv ).ToArray();
		var (yes, found) = (0u, false);
		for ( int i = 5; i < words.Length && words[i] >> 16 != 0; i += (int)(words[i] >> 16) )
		{
			var op = words[i] & 0xffff;
			if ( op == opConstantTrue ) yes = words[i + 2];
			if ( op != opIEqual || yes == 0 || words[i + 3] != words[i + 4] ) continue;

			words[i] = 4 << 16 | opCopyObject;
			words[i + 3] = yes;
			words[i + 4] = opNop;
			found = true;
		}

		return found ? MemoryMarshal.AsBytes<uint>( words ).ToArray() : null;
	}

	/// <summary>
	/// Says that a vertex shader's position has to come out the same as another's that works it out in the same way: a cutout's
	/// colour is only drawn where its depth is what was drawn first.
	/// </summary>
	static byte[] WithSamePositions( byte[] spirv )
	{
		const int opDecorate = 71, opMemberDecorate = 72, builtIn = 11, position = 0, invariant = 18;
		var words = MemoryMarshal.Cast<byte, uint>( spirv );
		var result = new List<uint>( words.Length + 4 );
		result.AddRange( words[..5] );
		for ( int i = 5; i < words.Length; )
		{
			var (op, count) = (words[i] & 0xffff, (int)(words[i] >> 16));
			result.AddRange( words.Slice( i, count ) );
			if ( op == opDecorate && count == 4 && words[i + 2] == builtIn && words[i + 3] == position ) result.AddRange( [3 << 16 | opDecorate, words[i + 1], invariant] );
			if ( op == opMemberDecorate && count == 5 && words[i + 3] == builtIn && words[i + 4] == position ) result.AddRange( [4 << 16 | opMemberDecorate, words[i + 1], words[i + 2], invariant] );
			i += count;
		}

		return MemoryMarshal.AsBytes<uint>( result.ToArray() ).ToArray();
	}

	static byte[] WithoutNonUniform( byte[] spirv )
	{
		const int opCapability = 17, opDecorate = 71, nonUniform = 5300, shaderNonUniform = 5301;
		var words = MemoryMarshal.Cast<byte, uint>( spirv );
		var result = new List<uint>( words.Length );
		result.AddRange( words[..5] );
		for ( int i = 5; i < words.Length; )
		{
			var (op, count) = (words[i] & 0xffff, (int)(words[i] >> 16));
			var capability = op == opCapability ? words[i + 1] : 0;
			if ( !(op == opDecorate && words[i + 2] == nonUniform) && capability is not (shaderNonUniform or >= 5306 and <= 5312) ) result.AddRange( words.Slice( i, count ) );
			i += count;
		}

		return MemoryMarshal.AsBytes<uint>( result.ToArray() ).ToArray();
	}

	[DllImport( Library )] static extern int spirv_specialize( uint* words, nuint count, uint* ids, uint* values, int constants, int optimize, uint** result, nuint* resultCount );
	[DllImport( Library )] static extern void spirv_free( uint* words );
}
