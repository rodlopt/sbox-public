using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using NativeEngine;

namespace Sandbox.Portable;

/// <summary>
/// LZ4, which navmeshes and the network's packets are packed with. What's packed here isn't as small as engine2 can make it at
/// its higher levels, but anything that reads LZ4 reads it.
/// </summary>
static unsafe partial class PortableEngine
{
	const uint FrameMagic = 0x184D2204;
	const int FrameHeader = 15, MinMatch = 4, LastLiterals = 5, MatchLimit = 12;

	static void InstallCompression()
	{
		LZ4Glue.__N.LZ4Glue_CompressBound = &PackedBound;
		LZ4Glue.__N.LZ4Glue_Compress = &PackBlock;
		LZ4Glue.__N.LZ4Glue_CompressHC = &PackBlockLevel;
		LZ4Glue.__N.LZ4Glue_Decompress = &UnpackBlock;
		LZ4Glue.__N.LZ4Glue_CompressFrameBound = &PackedFrameBound;
		LZ4Glue.__N.LZ4Glue_CompressFrame = &PackFrame;
		LZ4Glue.__N.LZ4Glue_GetFrameContentSize = &FrameContentSize;
		LZ4Glue.__N.LZ4Glue_DecompressFrame = &UnpackFrame;
	}

	static int Bound( int size ) => size < 0 ? 0 : size + size / 255 + 16;

	[UnmanagedCallersOnly] static int PackedBound( int size ) => Bound( size );
	[UnmanagedCallersOnly] static int PackedFrameBound( int size ) => Bound( size ) + FrameHeader + 8;
	[UnmanagedCallersOnly] static int PackBlock( IntPtr from, IntPtr to, int size, int room ) => Pack( new( (void*)from, size ), new( (void*)to, room ) );
	[UnmanagedCallersOnly] static int PackBlockLevel( IntPtr from, IntPtr to, int size, int room, int level ) => Pack( new( (void*)from, size ), new( (void*)to, room ) );
	[UnmanagedCallersOnly] static int UnpackBlock( IntPtr from, IntPtr to, int size, int room ) => Unpack( new( (void*)from, size ), new( (void*)to, room ), 0 );

	/// <summary>Returns how many bytes were written, or 0 when there's no room for them.</summary>
	internal static int Pack( ReadOnlySpan<byte> from, Span<byte> to )
	{
		if ( to.Length < Bound( from.Length ) ) return 0;

		const int bits = 12;
		Span<int> seen = stackalloc int[1 << bits];
		seen.Fill( -1 );
		var (written, literals, at) = (0, 0, 0);
		while ( at < from.Length - MatchLimit )
		{
			var next = BinaryPrimitives.ReadUInt32LittleEndian( from[at..] );
			ref var slot = ref seen[(int)(next * 2654435761u >> (32 - bits))];
			var match = slot;
			slot = at;
			if ( match < 0 || at - match > ushort.MaxValue || BinaryPrimitives.ReadUInt32LittleEndian( from[match..] ) != next )
			{
				// Faster over what doesn't repeat
				at += 1 + ((at - literals) >> 6);
				continue;
			}

			while ( at > literals && match > 0 && from[at - 1] == from[match - 1] ) (at, match) = (at - 1, match - 1);
			var length = MinMatch + from[(at + MinMatch)..^LastLiterals].CommonPrefixLength( from[(match + MinMatch)..] );
			Sequence( from[literals..at], to, ref written, length - MinMatch );
			BinaryPrimitives.WriteUInt16LittleEndian( to[written..], (ushort)(at - match) );
			written += 2;
			Rest( length - MinMatch, to, ref written );
			literals = at += length;
		}

		Sequence( from[literals..], to, ref written, 0 );
		return written;

		static void Sequence( ReadOnlySpan<byte> bytes, Span<byte> to, ref int written, int match )
		{
			to[written++] = (byte)(Math.Min( bytes.Length, 15 ) << 4 | Math.Min( match, 15 ));
			Rest( bytes.Length, to, ref written );
			bytes.CopyTo( to[written..] );
			written += bytes.Length;
		}

		static void Rest( int length, Span<byte> to, ref int written )
		{
			if ( length < 15 ) return;
			for ( length -= 15; length >= 255; length -= 255 ) to[written++] = 255;
			to[written++] = (byte)length;
		}
	}

	/// <summary>
	/// Unpack a block to <paramref name="to"/> from <paramref name="start"/>, before which is what earlier blocks were unpacked
	/// to. Returns how many bytes that was, or -1 if it isn't LZ4. It may come from another player, so nothing in it is trusted.
	/// </summary>
	internal static int Unpack( ReadOnlySpan<byte> from, Span<byte> to, int start )
	{
		var (read, written) = (0, start);
		while ( read < from.Length )
		{
			var token = from[read++];
			var literals = Length( token >> 4, from, ref read );
			if ( literals < 0 || literals > from.Length - read || literals > to.Length - written ) return -1;
			from.Slice( read, literals ).CopyTo( to[written..] );
			(read, written) = (read + literals, written + literals);
			if ( read == from.Length ) return written - start;

			if ( from.Length - read < 2 ) return -1;
			var back = BinaryPrimitives.ReadUInt16LittleEndian( from[read..] );
			read += 2;
			var length = Length( token & 15, from, ref read );
			if ( length < 0 || back == 0 || back > written || length > to.Length - written - MinMatch ) return -1;
			length += MinMatch;

			// A match can overlap what it makes, which repeats it
			while ( length > 0 )
			{
				var part = Math.Min( length, back );
				to.Slice( written - back, part ).CopyTo( to[written..] );
				(written, length) = (written + part, length - part);
			}
		}

		return -1;

		static int Length( int length, ReadOnlySpan<byte> from, ref int read )
		{
			if ( length < 15 ) return length;
			for (; ; )
			{
				if ( read >= from.Length || length > int.MaxValue - 255 ) return -1;
				var more = from[read++];
				length += more;
				if ( more != 255 ) return length;
			}
		}
	}

	/// <summary>A frame of one block, as large as it has to be, with the size of its content.</summary>
	[UnmanagedCallersOnly]
	static int PackFrame( IntPtr from, IntPtr to, int size, int room, int level )
	{
		var source = new ReadOnlySpan<byte>( (void*)from, size );
		var target = new Span<byte>( (void*)to, room );
		if ( room < Bound( size ) + FrameHeader + 8 ) return 0;

		// A block can be 4 MB at most
		const int block = 4 << 20;
		BinaryPrimitives.WriteUInt32LittleEndian( target, FrameMagic );
		target[4] = 0b0110_1000;
		target[5] = 0b0111_0000;
		BinaryPrimitives.WriteInt64LittleEndian( target[6..], size );
		target[14] = (byte)(Hash( target[4..14] ) >> 8);
		var written = FrameHeader;
		var packed = new byte[Bound( Math.Min( size, block ) )];
		for ( var at = 0; at < size; at += block )
		{
			var part = source.Slice( at, Math.Min( block, size - at ) );
			var length = Pack( part, packed );
			var stored = length <= 0 || length >= part.Length;
			var bytes = stored ? part : packed.AsSpan( 0, length );
			if ( room - written < bytes.Length + 8 ) return 0;
			BinaryPrimitives.WriteUInt32LittleEndian( target[written..], (uint)bytes.Length | (stored ? 0x80000000 : 0) );
			bytes.CopyTo( target[(written + 4)..] );
			written += 4 + bytes.Length;
		}

		BinaryPrimitives.WriteUInt32LittleEndian( target[written..], 0 );
		return written + 4;
	}

	/// <summary>-1 when it doesn't say, or isn't a frame.</summary>
	static long ContentSize( ReadOnlySpan<byte> frame ) =>
		frame.Length >= FrameHeader && BinaryPrimitives.ReadUInt32LittleEndian( frame ) == FrameMagic && (frame[4] & 8) != 0 ? BinaryPrimitives.ReadInt64LittleEndian( frame[6..] ) : -1;

	[UnmanagedCallersOnly] static long FrameContentSize( IntPtr from, int size ) => ContentSize( new( (void*)from, size ) );

	[UnmanagedCallersOnly]
	static int UnpackFrame( IntPtr from, IntPtr to, int size, int room )
	{
		var frame = new ReadOnlySpan<byte>( (void*)from, size );
		var target = new Span<byte>( (void*)to, room );
		if ( size < 7 || BinaryPrimitives.ReadUInt32LittleEndian( frame ) != FrameMagic || (frame[4] >> 6) != 1 ) return -1;

		// Independent blocks or not is the same here, as all of what's before is kept
		var (blockSums, sized, named) = ((frame[4] & 16) != 0, (frame[4] & 8) != 0, (frame[4] & 1) != 0);
		var (read, written) = (7 + (sized ? 8 : 0) + (named ? 4 : 0), 0);
		while ( size - read >= 4 )
		{
			var length = BinaryPrimitives.ReadUInt32LittleEndian( frame[read..] );
			read += 4;
			if ( length == 0 ) return written;
			var stored = (length & 0x80000000) != 0;
			length &= 0x7fffffff;
			if ( length > size - read ) return -1;
			var block = frame.Slice( read, (int)length );
			if ( stored )
			{
				if ( block.Length > room - written ) return -1;
				block.CopyTo( target[written..] );
				written += block.Length;
			}
			else
			{
				var made = Unpack( block, target, written );
				if ( made < 0 ) return -1;
				written += made;
			}

			read += (int)length + (blockSums ? 4 : 0);
		}

		return -1;
	}

	/// <summary>xxHash32 of less than 16 bytes, which is all a frame's header is.</summary>
	static uint Hash( ReadOnlySpan<byte> bytes )
	{
		var hash = 374761393u + (uint)bytes.Length;
		for ( ; bytes.Length >= 4; bytes = bytes[4..] ) hash = BitOperations.RotateLeft( hash + BinaryPrimitives.ReadUInt32LittleEndian( bytes ) * 3266489917u, 17 ) * 668265263u;
		foreach ( var one in bytes ) hash = BitOperations.RotateLeft( hash + one * 374761393u, 11 ) * 2654435761u;
		hash = (hash ^ hash >> 15) * 2246822519u;
		hash = (hash ^ hash >> 13) * 3266489917u;
		return hash ^ hash >> 16;
	}
}
