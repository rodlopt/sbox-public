using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Borealis.Source2.Compression;

/// <summary>
/// meshoptimizer's decoders in C#, for platforms the engine has no <see cref="MeshoptLibrary"/> for. Slower than that one's,
/// with the same results: they return its error codes, 0 for none.
/// </summary>
internal static class MeshoptDecoder
{
	const int Truncated = -2, PastEnd = -3, Unsupported = -1;

	const int BlockBytes = 8192, BlockVertices = 256, Group = 16, GroupReach = 24;

	static ReadOnlySpan<byte> Bits0 => [0, 2, 4, 8];
	static ReadOnlySpan<byte> Bits1 => [0, 1, 2, 4, 8];

	static int VerticesPerBlock( int stride ) => Math.Min( BlockBytes / stride & ~(Group - 1), BlockVertices );

	/// <summary><c>meshopt_encodeVertexBufferBound</c></summary>
	public static long VertexBound( long count, int stride )
	{
		var vertices = VerticesPerBlock( stride );
		var blocks = (count + vertices - 1) / vertices;
		return 1 + blocks * (stride / 4 + stride * (long)((vertices / Group + 3) / 4 + vertices)) + Math.Max( stride + stride / 4, 32 );
	}

	/// <summary><c>meshopt_encodeIndexBufferBound</c></summary>
	public static long IndexBound( long count, uint vertices )
	{
		var bits = 1;
		while ( bits < 32 && vertices > 1L << bits ) bits++;
		return 1 + count / 3 * (2 + 3 * ((bits + 1 + 6) / 7)) + 16;
	}

	/// <summary><c>meshopt_decodeVertexBuffer</c></summary>
	public static int DecodeVertices( Span<byte> output, int count, int stride, ReadOnlySpan<byte> source )
	{
		var version = source[0] & 0x0F;
		if ( version > 1 ) return Unsupported;

		// The first vertex to add to, then how each four bytes of one are stored
		var tail = stride + (version == 0 ? 0 : stride / 4);
		var paddedTail = Math.Max( tail, version == 0 ? 32 : 24 );
		if ( source.Length - 1 < paddedTail ) return Truncated;

		Span<byte> last = stackalloc byte[256];
		source.Slice( source.Length - tail, stride ).CopyTo( last );
		var channels = version == 0 ? default : source[^(stride / 4)..];

		// Rounded up to a group, each byte's run writes past its vertices
		Span<byte> bytes = stackalloc byte[4 * BlockVertices + Group];
		var at = 1;
		var perBlock = VerticesPerBlock( stride );
		for ( int first = 0; first < count; first += perBlock )
		{
			var vertices = Math.Min( perBlock, count - first );
			var block = output.Slice( first * stride, vertices * stride );
			var control = at;
			if ( version > 0 ) at += stride / 4;
			if ( at > source.Length ) return Truncated;

			for ( int k = 0; k < stride; k += 4 )
			{
				var modes = version == 0 ? 0 : source[control + k / 4];
				for ( int j = 0; j < 4; j++ )
				{
					var run = bytes[(j * vertices)..];
					switch ( version == 0 ? -1 : modes >> (j * 2) & 3 )
					{
						case 3:
							if ( source.Length - at < vertices ) return Truncated;
							source.Slice( at, vertices ).CopyTo( run );
							at += vertices;
							break;
						case 2:
							run[..vertices].Clear();
							break;
						case var mode:
							if ( !DecodeBytes( source, ref at, run[..((vertices + Group - 1) & ~(Group - 1))], mode < 0 ? Bits0 : Bits1[mode..] ) ) return Truncated;
							break;
					}
				}

				Undelta( block[k..], bytes, vertices, stride, last.Slice( k, 4 ), version == 0 ? 0 : channels[k / 4] );
			}

			block[^stride..].CopyTo( last );
		}

		return source.Length - at == paddedTail ? 0 : PastEnd;
	}

	/// <summary>
	/// One byte of each vertex: two bits for each group of 16 say how many bits its values take.
	/// </summary>
	static bool DecodeBytes( ReadOnlySpan<byte> source, ref int at, Span<byte> output, ReadOnlySpan<byte> widths )
	{
		var header = at;
		at += (output.Length / Group + 3) / 4;
		for ( int i = 0; i < output.Length; i += Group )
		{
			if ( source.Length - at < GroupReach ) return false;
			var group = i / Group;
			DecodeGroup( source, ref at, output.Slice( i, Group ), widths[source[header + group / 4] >> (group % 4 * 2) & 3] );
		}

		return true;
	}

	static void DecodeGroup( ReadOnlySpan<byte> source, ref int at, Span<byte> output, int bits )
	{
		if ( bits == 0 )
		{
			output.Clear();
			return;
		}

		if ( bits == 8 )
		{
			source.Slice( at, Group ).CopyTo( output );
			at += Group;
			return;
		}

		// A value with every bit set is stored whole, after the group
		var escape = (1 << bits) - 1;
		var whole = at + Group * bits / 8;
		var perByte = 8 / bits;
		for ( int i = 0; i < Group; i++ )
		{
			var place = i % perByte;

			// Single bits go from the lowest, the others from the highest
			var value = source[at + i / perByte] >> (bits == 1 ? place : 8 - bits * (place + 1)) & escape;
			output[i] = value == escape ? source[whole++] : (byte)value;
		}

		at = whole;
	}

	/// <summary>
	/// Four bytes of each vertex, stored as the difference to the vertex before: of bytes, of shorts or of all the bits.
	/// </summary>
	static void Undelta( Span<byte> output, ReadOnlySpan<byte> bytes, int vertices, int stride, ReadOnlySpan<byte> last, int channel )
	{
		var previous = BinaryPrimitives.ReadUInt32LittleEndian( last );
		var turn = channel >> 4;
		for ( int i = 0; i < vertices; i++ )
		{
			uint value = bytes[i] | (uint)bytes[i + vertices] << 8 | (uint)bytes[i + vertices * 2] << 16 | (uint)bytes[i + vertices * 3] << 24;
			previous = (channel & 3) switch
			{
				0 => Add( Unzigzag( value, 0x01010101, 0x7F7F7F7F, 0xFF ), previous, 0x7F7F7F7F ),
				1 => Add( Unzigzag( value, 0x00010001, 0x7FFF7FFF, 0xFFFF ), previous, 0x7FFF7FFF ),
				_ => BitOperations.RotateRight( value, turn ) ^ previous,
			};
			BinaryPrimitives.WriteUInt32LittleEndian( output[(i * stride)..], previous );
		}
	}

	// On all the bytes or shorts in it at once
	static uint Unzigzag( uint value, uint ones, uint low, uint full ) => value >> 1 & low ^ (value & ones) * full;

	static uint Add( uint a, uint b, uint low ) => (a & low) + (b & low) ^ (a ^ b) & ~low;

	/// <summary><c>meshopt_decodeIndexBuffer</c></summary>
	public static int DecodeIndices( Span<byte> output, int count, int indexSize, ReadOnlySpan<byte> source )
	{
		var version = source[0] & 0x0F;
		if ( version > 1 ) return Unsupported;
		if ( source.Length < 1 + count / 3 + 16 ) return Truncated;

		// The last edges and vertices, which triangles refer back to
		Span<(uint A, uint B)> edges = stackalloc (uint, uint)[16];
		Span<uint> recent = stackalloc uint[16];
		edges.Fill( (uint.MaxValue, uint.MaxValue) );
		recent.Fill( uint.MaxValue );
		var (edge, vertex) = (0, 0);
		var (next, last) = (0u, 0u);

		var highest = version > 0 ? 13 : 15;
		var end = source.Length - 16;
		var table = source[end..];
		var at = 1 + count / 3;
		for ( int i = 0; i < count; i += 3 )
		{
			// What a triangle reads at most fits in the 16 bytes of the table
			if ( at > end ) return Truncated;

			var code = source[1 + i / 3];
			uint a, b, c;
			if ( code < 0xF0 )
			{
				// Shares an edge
				(a, b) = edges[edge - 1 - (code >> 4) & 15];
				var third = code & 15;
				var pushed = true;
				if ( third == 0 ) c = next++;
				else if ( third < highest ) (c, pushed) = (recent[vertex - 1 - third & 15], false);
				else last = c = third == 15 ? Index( source, ref at, last ) : third == 13 ? last - 1 : last + 1;

				if ( pushed ) recent[vertex++ & 15] = c;
			}
			else
			{
				var far = code >= 0xFE;
				var rest = far ? source[at++] : table[code & 15];
				var (second, third) = (rest >> 4, rest & 15);
				if ( far && rest == 0 ) next = 0;

				a = code == 0xFF ? 0 : next++;
				b = second == 0 ? next++ : recent[vertex - second & 15];
				c = third == 0 ? next++ : recent[vertex - third & 15];
				if ( code == 0xFF ) last = a = Index( source, ref at, last );
				if ( far && second == 15 ) last = b = Index( source, ref at, last );
				if ( far && third == 15 ) last = c = Index( source, ref at, last );

				recent[vertex++ & 15] = a;
				if ( second == 0 || (far && second == 15) ) recent[vertex++ & 15] = b;
				if ( third == 0 || (far && third == 15) ) recent[vertex++ & 15] = c;
				edges[edge++ & 15] = (b, a);
			}

			edges[edge++ & 15] = (c, b);
			edges[edge++ & 15] = (a, c);

			if ( indexSize == 2 )
			{
				var to = MemoryMarshal.Cast<byte, ushort>( output ).Slice( i, 3 );
				(to[0], to[1], to[2]) = ((ushort)a, (ushort)b, (ushort)c);
			}
			else
			{
				var to = MemoryMarshal.Cast<byte, uint>( output ).Slice( i, 3 );
				(to[0], to[1], to[2]) = (a, b, c);
			}
		}

		return at == end ? 0 : PastEnd;
	}

	/// <summary>
	/// An index as its difference to the last one stored like this, seven bits a byte.
	/// </summary>
	static uint Index( ReadOnlySpan<byte> source, ref int at, uint last )
	{
		var value = 0u;
		for ( int shift = 0; shift < 35; shift += 7 )
		{
			var part = source[at++];
			value |= (uint)(part & 127) << shift;
			if ( part < 128 ) break;
		}

		return last + (value >> 1 ^ (uint)-(int)(value & 1));
	}
}
