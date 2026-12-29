using Borealis.Source2.Materials;
using Borealis.Vulkan;
using System.Buffers.Binary;

namespace BorealisAndroid;

/// <summary>
/// Rewrites block compressed textures as RGBA8 for GPUs that can't read them, as phones often can't. Knows the blocks the
/// test's materials have: BC1, BC4 and BC7's modes of one subset.
/// </summary>
internal static class BlockTextures
{
	const byte FormatRgba8888 = 4;

	/// <summary>
	/// A compiled texture's file with its mips decoded. Null if it isn't compressed, throws if a block isn't one we know.
	/// </summary>
	public static byte[] Decode( byte[] file )
	{
		var texture = TextureFile.Read( file );
		if ( !texture.Format.IsCompressed() ) return null;

		// The mips follow the resource, whose size it starts with
		var end = BinaryPrimitives.ReadInt32LittleEndian( file );
		using var output = new MemoryStream();
		output.Write( file, 0, end );

		for ( int mip = texture.Mips - 1; mip >= 0; mip-- )
			output.Write( DecodeMip( texture, mip ) );

		// The extra data lists compressed mip sizes, and these aren't
		var bytes = output.ToArray();
		var header = FindData( bytes );
		bytes[header + 26] = FormatRgba8888;
		BinaryPrimitives.WriteInt32LittleEndian( bytes.AsSpan( header + 36 ), 0 );
		return bytes;
	}

	static int FindData( ReadOnlySpan<byte> file )
	{
		var blocks = 8 + BinaryPrimitives.ReadInt32LittleEndian( file[8..] );
		var count = BinaryPrimitives.ReadInt32LittleEndian( file[12..] );
		for ( int i = 0; i < count; i++ )
		{
			var block = blocks + i * 12;
			if ( file.Slice( block, 4 ).SequenceEqual( "DATA"u8 ) ) return block + 4 + BinaryPrimitives.ReadInt32LittleEndian( file[(block + 4)..] );
		}

		throw new InvalidDataException( "Texture has no header" );
	}

	/// <summary>
	/// A mip's slices as RGBA8, one after another.
	/// </summary>
	public static byte[] DecodeMip( TextureFile texture, int mip )
	{
		var (width, height) = (Math.Max( texture.Width >> mip, 1 ), Math.Max( texture.Height >> mip, 1 ));
		var source = texture.Mip( mip );
		var blockBytes = texture.Format is Format.BC1Unorm or Format.BC4Unorm ? 8 : 16;
		var (across, down) = ((width + 3) / 4, (height + 3) / 4);
		var slices = source.Length / (across * down * blockBytes);
		var pixels = new byte[width * height * 4 * slices];
		Span<byte> block = stackalloc byte[64];

		for ( int i = 0; i < across * down * slices; i++ )
		{
			DecodeBlock( texture.Format, source.Slice( i * blockBytes, blockBytes ), block );

			var slice = i / (across * down);
			var (left, top) = (i % across * 4, i / across % down * 4);
			for ( int y = 0; y < Math.Min( 4, height - top ); y++ )
			{
				var row = ((slice * height + top + y) * width + left) * 4;
				block.Slice( y * 16, Math.Min( 4, width - left ) * 4 ).CopyTo( pixels.AsSpan( row ) );
			}
		}

		return pixels;
	}

	static void DecodeBlock( Format format, ReadOnlySpan<byte> source, Span<byte> pixels )
	{
		switch ( format )
		{
			case Format.BC1Unorm: DecodeBC1( source, pixels ); break;
			case Format.BC4Unorm: DecodeBC4( source, pixels ); break;
			case Format.BC7Unorm: DecodeBC7( source, pixels ); break;
			default: throw new NotSupportedException( $"{format} textures" );
		}
	}

	static void DecodeBC1( ReadOnlySpan<byte> source, Span<byte> pixels )
	{
		int c0 = BinaryPrimitives.ReadUInt16LittleEndian( source ), c1 = BinaryPrimitives.ReadUInt16LittleEndian( source[2..] );
		var indices = BinaryPrimitives.ReadUInt32LittleEndian( source[4..] );

		// Four colours, the last transparent black when there are three
		Span<byte> palette = stackalloc byte[16];
		palette.Fill( 255 );
		Unpack565( c0, palette );
		Unpack565( c1, palette[4..] );
		for ( int i = 0; i < 3; i++ )
		{
			int a = palette[i], b = palette[4 + i];
			palette[8 + i] = (byte)(c0 > c1 ? (2 * a + b + 1) / 3 : (a + b) / 2);
			palette[12 + i] = (byte)(c0 > c1 ? (a + 2 * b + 1) / 3 : 0);
		}

		if ( c0 <= c1 ) palette[15] = 0;

		for ( int i = 0; i < 16; i++ )
			palette.Slice( (int)(indices >> (i * 2) & 3) * 4, 4 ).CopyTo( pixels[(i * 4)..] );
	}

	static void Unpack565( int color, Span<byte> rgb )
	{
		int r = color >> 11, g = color >> 5 & 63, b = color & 31;
		rgb[0] = (byte)(r << 3 | r >> 2);
		rgb[1] = (byte)(g << 2 | g >> 4);
		rgb[2] = (byte)(b << 3 | b >> 2);
	}

	static void DecodeBC4( ReadOnlySpan<byte> source, Span<byte> pixels )
	{
		int r0 = source[0], r1 = source[1];
		var indices = BinaryPrimitives.ReadUInt64LittleEndian( source ) >> 16;

		for ( int i = 0; i < 16; i++ )
		{
			var index = (int)(indices >> (i * 3) & 7);
			var steps = r0 > r1 ? 7 : 5;
			var red = index switch
			{
				0 => r0,
				1 => r1,
				6 when steps == 5 => 0,
				7 when steps == 5 => 255,
				_ => (r0 * (steps + 1 - index) + r1 * (index - 1) + steps / 2) / steps
			};

			(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = ((byte)red, 0, 0, 255);
		}
	}

	static ReadOnlySpan<byte> Weights2 => [0, 21, 43, 64];
	static ReadOnlySpan<byte> Weights4 => [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

	static void DecodeBC7( ReadOnlySpan<byte> source, Span<byte> pixels )
	{
		var bits = BinaryPrimitives.ReadUInt128LittleEndian( source );
		int Take( int count )
		{
			var value = (int)(uint)(bits & ((UInt128.One << count) - 1));
			bits >>= count;
			return value;
		}

		var mode = System.Numerics.BitOperations.TrailingZeroCount( source[0] );
		if ( mode is not (5 or 6) ) throw new NotSupportedException( $"BC7 blocks of mode {mode}" );
		Take( mode + 1 );

		// Both ends of each channel: 5 has 8 bits of alpha and its own indices for it, 6 a lowest bit that an end's channels share
		var rotation = mode == 5 ? Take( 2 ) : 0;
		Span<int> ends = stackalloc int[8];
		for ( int i = 0; i < 8; i++ ) ends[i] = Take( mode == 5 && i >= 6 ? 8 : 7 );
		if ( mode == 5 )
		{
			for ( int i = 0; i < 6; i++ ) ends[i] = ends[i] << 1 | ends[i] >> 6;
		}
		else
		{
			int low0 = Take( 1 ), low1 = Take( 1 );
			for ( int i = 0; i < 8; i++ ) ends[i] = ends[i] << 1 | (i % 2 == 0 ? low0 : low1);
		}

		var indexBits = mode == 5 ? 2 : 4;
		var weights = mode == 5 ? Weights2 : Weights4;
		static byte Mix( int a, int b, int weight ) => (byte)((a * (64 - weight) + b * weight + 32) >> 6);

		// The first index is a bit short, its top bit is always 0
		for ( int i = 0; i < 16; i++ )
		{
			var weight = weights[Take( i == 0 ? indexBits - 1 : indexBits )];
			for ( int c = 0; c < (mode == 5 ? 3 : 4); c++ ) pixels[i * 4 + c] = Mix( ends[c * 2], ends[c * 2 + 1], weight );
		}

		if ( mode == 6 ) return;
		for ( int i = 0; i < 16; i++ )
		{
			pixels[i * 4 + 3] = Mix( ends[6], ends[7], weights[Take( i == 0 ? 1 : 2 )] );
			if ( rotation > 0 ) (pixels[i * 4 + 3], pixels[i * 4 + rotation - 1]) = (pixels[i * 4 + rotation - 1], pixels[i * 4 + 3]);
		}
	}
}
