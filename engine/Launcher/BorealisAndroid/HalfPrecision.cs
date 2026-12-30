using System.Runtime.InteropServices;

namespace BorealisAndroid;

/// <summary>
/// Marks what a pixel shader may work out with 16 bits (RelaxedPrecision), which a phone's GPU does twice as much of at once.
/// Slang marks nothing. Only values whose range is known to fit are, and nothing that a position, a texture coordinate, a depth,
/// an integer or a division is made from: there the 11 bits a half has would show.
/// </summary>
internal static class HalfPrecision
{
	const int OpExtInst = 12, OpTypeFloat = 22, OpTypeVector = 23;
	const int OpConstant = 43, OpConstantComposite = 44, OpConstantNull = 46, OpVariable = 59, OpLoad = 61, OpStore = 62, OpAccessChain = 65, OpDecorate = 71;
	const int OpVectorShuffle = 79, OpCompositeConstruct = 80, OpCompositeExtract = 81, OpCompositeInsert = 82, OpCopyObject = 83;
	const int OpSampleImplicit = 87, OpSampleDrefExplicit = 90, OpImageFetch = 95, OpImageGather = 96;
	const int OpFNegate = 127, OpFAdd = 129, OpFSub = 131, OpFMul = 133, OpFDiv = 136, OpVectorTimesScalar = 142, OpDot = 148;
	const int OpSelect = 169, OpPhi = 245, OpFunction = 54;
	const int RelaxedPrecision = 0, BuiltIn = 11, StorageOutput = 3;
	const int SmoothStep = 49, Normalize = 69;

	/// <summary>
	/// The largest a half may have to hold, well below its own 65504 so that what's made of it on the way fits too.
	/// </summary>
	const float Largest = 16000;

	/// <summary>
	/// The most a texture is taken to hold. What the engine keeps light in can hold 65024, which only the sun's disc comes near.
	/// </summary>
	const float LargestTexel = 1024;

	/// <summary>
	/// Below this a half loses digits, so it can't be divided by.
	/// </summary>
	const float Smallest = 1 / 256f;

	readonly record struct Range( float Low, float High )
	{
		public static readonly Range Unknown = new( float.NegativeInfinity, float.PositiveInfinity );
		public static readonly Range None = new( float.PositiveInfinity, float.NegativeInfinity );
		public bool IsNone => Low > High;
		public bool Fits => Low >= -Largest && High <= Largest;
		public Range With( Range other ) => new( Math.Min( Low, other.Low ), Math.Max( High, other.High ) );

		public static Range operator +( Range a, Range b ) => Known( a.Low + b.Low, a.High + b.High );
		public static Range operator -( Range a ) => new( -a.High, -a.Low );
		public static Range operator *( Range a, Range b )
		{
			var (w, x, y, z) = (a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High);
			return Known( Math.Min( Math.Min( w, x ), Math.Min( y, z ) ), Math.Max( Math.Max( w, x ), Math.Max( y, z ) ) );
		}

		public Range Inverse => Low > 0 || High < 0 ? Known( 1 / High, 1 / Low ) : Unknown;

		static Range Known( float low, float high ) => float.IsNaN( low ) || float.IsNaN( high ) ? Unknown : new( low, high );
	}

	/// <summary>
	/// The pixel shader with its marks, or as it was when there's nothing to mark.
	/// </summary>
	public static byte[] Mark( byte[] spirv )
	{
		var words = MemoryMarshal.Cast<byte, uint>( spirv ).ToArray();
		var bound = (int)words[3];
		var types = new int[bound];         // Of a type: how many floats, 0 for another type
		var typeOf = new uint[bound];
		var ranges = new Range[bound];
		var builtIn = new bool[bound];
		var outputs = new bool[bound];      // Of a variable, or a pointer into one
		var glsl = 0u;
		var body = 0;
		var annotationsEnd = 0;
		Array.Fill( ranges, Range.Unknown );

		for ( int i = 5; i < words.Length; i += Count( words, i ) )
		{
			if ( Count( words, i ) == 0 ) return spirv;
			var op = Op( words[i] );
			if ( op == OpFunction ) { body = i; break; }
			if ( annotationsEnd == 0 && op is >= 19 and <= 39 ) annotationsEnd = i;
			switch ( op )
			{
				case 11: glsl = words[i + 1]; break;
				case OpDecorate when words[i + 2] == BuiltIn: builtIn[words[i + 1]] = true; break;
				case OpDecorate when words[i + 2] == RelaxedPrecision: return spirv;
				case OpTypeFloat when words[i + 2] == 32: types[words[i + 1]] = 1; break;
				case OpTypeVector when types[words[i + 2]] == 1: types[words[i + 1]] = (int)words[i + 3]; break;
				case OpVariable: outputs[words[i + 2]] = words[i + 3] == StorageOutput && !builtIn[words[i + 2]]; break;
				case OpConstant when types[words[i + 1]] == 1:
					var value = BitConverter.UInt32BitsToSingle( words[i + 3] );
					(typeOf[words[i + 2]], ranges[words[i + 2]]) = (words[i + 1], float.IsNaN( value ) ? Range.Unknown : new( value, value ));
					break;
				case OpConstantNull when types[words[i + 1]] > 0:
					(typeOf[words[i + 2]], ranges[words[i + 2]]) = (words[i + 1], new( 0, 0 ));
					break;
				case OpConstantComposite when types[words[i + 1]] > 0:
					(typeOf[words[i + 2]], ranges[words[i + 2]]) = (words[i + 1], Union( words, i + 3, i + Count( words, i ), ranges ));
					break;
			}
		}

		if ( body == 0 || annotationsEnd == 0 || glsl == 0 ) return spirv;

		// What a value can be, from what it's made of. In a loop that's also itself, and one that keeps growing isn't known
		const int rounds = 8;
		for ( int i = body; i < words.Length; i += Count( words, i ) )
		{
			if ( Count( words, i ) == 0 ) return spirv;
			if ( Result( words, i, types ) is var id and > 0 ) (typeOf[id], ranges[id]) = (words[i + 1], Range.None);
			if ( Op( words[i] ) is OpLoad or 86 or 100 or OpCopyObject or 400 ) typeOf[words[i + 2]] = words[i + 1];
			if ( Op( words[i] ) == OpAccessChain ) outputs[words[i + 2]] = outputs[words[i + 3]];
		}

		for ( int round = 0, changed = 1; changed > 0; round++ )
		{
			changed = 0;
			for ( int i = body; i < words.Length; i += Count( words, i ) )
			{
				if ( Result( words, i, types ) is not (var id and > 0) ) continue;
				var range = ranges[id].With( RangeOf( words, i, ranges, types, typeOf, glsl ) );
				if ( range == ranges[id] ) continue;
				ranges[id] = round < rounds ? range : Range.Unknown;
				changed++;
			}
		}

		// What needs all its digits, and so does what it's made from
		var exact = new bool[bound];
		for ( var changed = true; changed; )
		{
			changed = false;
			for ( int i = body; i < words.Length; i += Count( words, i ) )
			{
				var id = Result( words, i, types );
				changed |= Need( words, i, id > 0 && exact[id], exact, ranges, types, typeOf, outputs, glsl );
			}
		}

		var marks = new List<uint>();
		for ( int i = body; i < words.Length; i += Count( words, i ) )
		{
			if ( Result( words, i, types ) is not (var id and > 0) || exact[id] || !ranges[id].Fits || ranges[id].IsNone || Op( words[i] ) == OpLoad || !Takes( words, i, ranges, types, typeOf ) ) continue;
			marks.AddRange( [3 << 16 | OpDecorate, (uint)id, RelaxedPrecision] );
		}

		return marks.Count == 0 ? spirv : MemoryMarshal.AsBytes<uint>( [.. words[..annotationsEnd], .. marks, .. words[annotationsEnd..]] ).ToArray();
	}

	static int Op( uint word ) => (int)(word & 0xffff);
	static int Count( uint[] words, int at ) => (int)(words[at] >> 16);

	/// <summary>
	/// The float or vector an instruction of a function makes, or 0.
	/// </summary>
	static int Result( uint[] words, int at, int[] types )
	{
		var known = Op( words[at] ) is OpExtInst or OpLoad or 77 or 78 or (>= OpVectorShuffle and <= OpCopyObject) or (>= OpSampleImplicit and <= 98) or 111 or 112 or 124
			or 127 or 129 or 131 or 133 or 136 or 140 or 141 or 142 or 144 or 145 or 148 or OpSelect or OpPhi or (>= 207 and <= 215) or 400;
		return known && Count( words, at ) > 2 && words[at + 1] < types.Length && types[words[at + 1]] > 0 ? (int)words[at + 2] : 0;
	}

	static Range Union( uint[] words, int from, int to, Range[] ranges, int step = 1 )
	{
		var all = Range.None;
		for ( int i = from; i < to; i += step ) all = all.With( ranges[words[i]] );
		return all;
	}

	static Range RangeOf( uint[] words, int at, Range[] ranges, int[] types, uint[] typeOf, uint glsl )
	{
		var end = at + Count( words, at );
		Range Of( int operand ) => ranges[words[at + 3 + operand]];
		bool Waits( int from, int to )
		{
			for ( int i = from; i < to; i++ ) if ( ranges[words[i]].IsNone ) return true;
			return false;
		}

		switch ( Op( words[at] ) )
		{
			case OpPhi: return Union( words, at + 3, end, ranges, 2 );
			case OpCompositeConstruct: return Waits( at + 3, end ) ? Range.None : Union( words, at + 3, end, ranges );
			case OpVectorShuffle: return Of( 0 ).With( Of( 1 ) );
			case OpCompositeExtract or OpCopyObject or 400 or 77: return types[typeOf[words[at + 3]]] > 0 ? Of( 0 ) : Range.Unknown;
			case OpCompositeInsert: return Of( 0 ).With( Of( 1 ) );
			case OpSelect: return Of( 1 ).With( Of( 2 ) );
			case 89 or 90 or 97 or 98: return new( 0, 1 );

			// One texel by its number is often data, a position for one
			case OpImageFetch: return Range.Unknown;
			case >= OpSampleImplicit and <= OpImageGather: return new( -LargestTexel, LargestTexel );
			case >= 207 and <= 215: return Of( 0 ) is { IsNone: false } from ? from + -from : Range.None;
			case OpFNegate: return Waits( at + 3, at + 4 ) ? Range.None : -Of( 0 );
			case OpFAdd: return Waits( at + 3, at + 5 ) ? Range.None : Of( 0 ) + Of( 1 );
			case OpFSub: return Waits( at + 3, at + 5 ) ? Range.None : Of( 0 ) + -Of( 1 );
			case OpFMul or OpVectorTimesScalar:
				if ( Waits( at + 3, at + 5 ) ) return Range.None;
				var product = Of( 0 ) * Of( 1 );
				return words[at + 3] == words[at + 4] ? new( 0, product.High ) : product;
			case OpFDiv: return Waits( at + 3, at + 5 ) ? Range.None : Of( 0 ) * Of( 1 ).Inverse;
			case OpDot:
				if ( Waits( at + 3, at + 5 ) ) return Range.None;
				var one = Of( 0 ) * Of( 1 );
				var n = types[typeOf[words[at + 3]]];
				return new( words[at + 3] == words[at + 4] ? 0 : one.Low * n, one.High * n );
			case OpExtInst when words[at + 3] == glsl: break;
			default: return Range.Unknown;
		}

		if ( Waits( at + 5, end ) ) return Range.None;
		Range Arg( int i ) => ranges[words[at + 5 + i]];
		var first = Arg( 0 );
		switch ( words[at + 4] )
		{
			case 1 or 2 or 3 or 8 or 9: return new( first.Low - 1, first.High + 1 );                    // Round, RoundEven, Trunc, Floor, Ceil
			case 4: return new( first is { Low: <= 0, High: >= 0 } ? 0 : Math.Min( Math.Abs( first.Low ), Math.Abs( first.High ) ), Math.Max( Math.Abs( first.Low ), Math.Abs( first.High ) ) );
			case 6: return new( -1, 1 );                                                                // FSign
			case 10: return new( 0, 1 );                                                                // Fract
			case 13 or 14: return new( -1, 1 );                                                         // Sin, Cos
			case 26: return first is { Low: >= 0, High: <= 1 } && Arg( 1 ).Low >= 0 ? new( 0, 1 ) : new( 0, float.PositiveInfinity );
			case 27 or 29: return first.High <= 13 ? new( 0, MathF.Pow( words[at + 4] == 27 ? MathF.E : 2, first.High ) ) : new( 0, float.PositiveInfinity );
			case 31: return new( 0, first.High >= 0 ? MathF.Sqrt( first.High ) : 0 );
			case 32: return first.Low > 0 ? new( 0, 1 / MathF.Sqrt( first.Low ) ) : new( 0, float.PositiveInfinity );
			case 37 or 79: return new( Math.Min( first.Low, Arg( 1 ).Low ), Math.Min( first.High, Arg( 1 ).High ) );
			case 40 or 80: return new( Math.Max( first.Low, Arg( 1 ).Low ), Math.Max( first.High, Arg( 1 ).High ) );
			case 43 or 81:
				var (low, high) = (Math.Max( first.Low, Arg( 1 ).Low ), Math.Min( first.High, Arg( 2 ).High ));
				return new( Math.Min( low, Arg( 2 ).High ), Math.Max( high, Arg( 1 ).Low ) );
			case 46:                                                                                    // FMix
				var by = Arg( 2 );
				return by is { Low: >= 0, High: <= 1 } ? first.With( Arg( 1 ) ) : first + (Arg( 1 ) + -first) * by;
			case 48 or SmoothStep: return new( 0, 1 );                                                  // Step
			case Normalize: return new( -1, 1 );
			case 71:                                                                                    // Reflect
				return first is { Low: >= -1.01f, High: <= 1.01f } && Arg( 1 ) is { Low: >= -1.01f, High: <= 1.01f } ? new( -1.01f, 1.01f ) : Range.Unknown;
			default: return Range.Unknown;
		}
	}

	/// <summary>
	/// Whether an instruction can do with halves of what it's made from, which a GPU may shorten before it starts: what comes out
	/// of a frac or a clamp is small whatever goes in, but the frac of more than a half can hold isn't a number, and draws black.
	/// </summary>
	static bool Takes( uint[] words, int at, Range[] ranges, int[] types, uint[] typeOf )
	{
		var op = Op( words[at] );
		if ( op is >= OpSampleImplicit and <= 98 ) return true;

		// What these divide by inside can be too small for a half
		if ( op == OpExtInst && words[at + 4] is Normalize or SmoothStep ) return false;

		// Words that aren't ids at the end of some do no harm: at worst it's left as it was
		for ( int i = at + (op == OpExtInst ? 5 : 3), end = at + Count( words, at ); i < end; i++ )
		{
			if ( words[i] < ranges.Length && typeOf[words[i]] is > 0 and var type && types[type] > 0 && !ranges[words[i]].Fits ) return false;
		}

		return true;
	}

	/// <summary>
	/// Marks what an instruction needs all the digits of. Returns whether that's news.
	/// </summary>
	static bool Need( uint[] words, int at, bool exactResult, bool[] exact, Range[] ranges, int[] types, uint[] typeOf, bool[] outputs, uint glsl )
	{
		var (op, end, news) = (Op( words[at] ), at + Count( words, at ), false);
		void All( int from, int to, int step = 1 )
		{
			for ( int i = from; i < to; i += step )
			{
				if ( words[i] >= exact.Length || exact[words[i]] ) continue;
				news = exact[words[i]] = true;
			}
		}

		switch ( op )
		{
			// Where a cube map is read too: a half's steps are half a texel of the sky's
			case >= OpSampleImplicit and <= OpImageGather: All( at + 4, end ); break;
			// What's compared with something can do without
			case >= 180 and <= 191: break;
			case OpStore: if ( !outputs[words[at + 1]] ) All( at + 2, at + 3 ); break;
			// How a direction changes from pixel to pixel is only for how rough it looks from afar
			case >= 207 and <= 215: if ( exactResult || ranges[words[at + 3]] is not { Low: >= -1.01f, High: <= 1.01f } ) All( at + 3, end ); break;
			case OpFDiv:
				if ( exactResult ) All( at + 3, end );
				else if ( !Divides( ranges[words[at + 4]] ) ) All( at + 4, at + 5 );
				break;
			case OpExtInst when words[at + 3] == glsl:
				// Raising to a power, a logarithm, one over a root and a step between edges close together make more of an error, the rest don't
				var steep = words[at + 4] is 28 or 30 or SmoothStep || words[at + 4] == 32 && !Divides( ranges[words[at + 5]] ) || words[at + 4] == 26 && !(ranges[words[at + 6]].High <= 8);
				if ( exactResult || steep ) All( at + 5, end );
				break;
			case OpPhi: if ( exactResult ) All( at + 3, end, 2 ); break;
			case OpVectorShuffle: if ( exactResult ) All( at + 3, at + 5 ); break;
			case OpCompositeExtract: if ( exactResult ) All( at + 3, at + 4 ); break;
			case OpCompositeInsert: if ( exactResult ) All( at + 3, at + 5 ); break;
			case OpFMul or OpVectorTimesScalar or OpCompositeConstruct or OpSelect or OpFNegate or OpFAdd or OpFSub or OpDot or OpCopyObject or 400:
				if ( exactResult ) All( at + 3, end );
				break;
			case OpLoad or OpAccessChain or 246 or 247 or 248 or 249 or 250 or 251 or 253 or 255: break;
			// Whatever this isn't about. Words that aren't ids do no harm
			default: All( at + 1, end ); break;
		}

		return news;
	}

	static bool Divides( Range range ) => range.Low >= Smallest || range.High <= -Smallest;
}
