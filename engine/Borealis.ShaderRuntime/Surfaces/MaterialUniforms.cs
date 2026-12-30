using System.Runtime.InteropServices;

namespace Borealis.Slang;

/// <summary>
/// Makes a compiled shader read its material's record from a uniform buffer bound at that record, in place of the storage
/// buffer that holds every material's and the offset in it. The GPU of a phone has the values of a uniform buffer at hand,
/// where each read of a storage buffer is one from memory for every pixel. For CPU-driven draws, one material each.
/// </summary>
public static class MaterialUniforms
{
	/// <summary>The most bytes a record can have: what every device takes for a uniform buffer.</summary>
	const int MostBytes = 16384;

	/// <summary>The shader changed, or as it was when a stage of it reads its material in a way this doesn't know.</summary>
	public static CompiledShader Convert( CompiledShader shader )
	{
		var size = (Math.Max( shader.Material.Size, 4 ) + 15) & ~15;
		if ( size > MostBytes ) return shader;

		var stages = new Dictionary<CompiledStage, CompiledStage>( ReferenceEqualityComparer.Instance );
		foreach ( var pass in shader.Passes.Values )
		{
			foreach ( var stage in new[] { pass.Vertex, pass.Pixel } )
			{
				if ( stage is null || stages.ContainsKey( stage ) ) continue;
				if ( Convert( stage, size ) is not { } converted ) return shader;
				stages[stage] = converted;
			}
		}

		return new CompiledShader
		{
			Name = shader.Name,
			Tier = shader.Tier,
			Path = shader.Path,
			Material = shader.Material,
			Passes = shader.Passes.ToDictionary( x => x.Key, x => new CompiledPass
			{
				Name = x.Value.Name,
				Vertex = x.Value.Vertex is { } vertex ? stages[vertex] : null,
				Pixel = x.Value.Pixel is { } pixel ? stages[pixel] : null,
			} ),
			Generated = shader.Generated,
			Hooks = shader.Hooks,
			GpuDrivenError = shader.GpuDrivenError,
			Milliseconds = shader.Milliseconds,
			Dependencies = shader.Dependencies,
			FromCache = shader.FromCache,
			Offline = shader.Offline,
			Metadata = shader.Metadata,
		};
	}

	static CompiledStage Convert( CompiledStage stage, int size )
	{
		// One without the binding may still pass the offset on, for a stage that has it
		var records = stage.Bindings.FirstOrDefault( x => x.Kind == BindingKind.MaterialRecords );
		if ( stage.Spirv is not { } spirv || Rewrite( spirv, records?.Set ?? -1, records?.Binding ?? -1, size ) is not { } made ) return null;

		return new CompiledStage
		{
			Stage = stage.Stage,
			Entry = stage.Entry,
			Spirv = made,
			Bindings = [.. stage.Bindings.Select( x => x == records ? x with { Kind = BindingKind.MaterialRecord, Size = size } : x )],
			Globals = stage.Globals,
			Inputs = stage.Inputs,
			Specializations = stage.Specializations,
		};
	}

	const uint OpName = 5, OpMemberName = 6, OpEntryPoint = 15, OpTypeInt = 21, OpTypeVector = 23, OpTypeArray = 28, OpTypeStruct = 30, OpTypePointer = 32,
		OpConstant = 43, OpFunction = 54, OpVariable = 59, OpLoad = 61, OpAccessChain = 65, OpInBoundsAccessChain = 66, OpDecorate = 71, OpMemberDecorate = 72,
		OpCopyObject = 83, OpBitcast = 124, OpShiftRightLogical = 194, OpBitwiseAnd = 199;

	const uint ArrayStride = 6, Block = 2, Binding = 33, DescriptorSet = 34, Offset = 35, Uniform = 2, PushConstant = 9;

	/// <summary>
	/// The module with its storage buffer at that set and binding made a uniform buffer of <paramref name="size"/> bytes, and the
	/// offset draws give it by push constant made 0. Null when it uses either in a way that's not one 32-bit value at a time.
	/// </summary>
	internal static byte[] Rewrite( byte[] spirv, int set, int binding, int size )
	{
		var words = MemoryMarshal.Cast<byte, uint>( spirv ).ToArray();
		var bound = words[3];
		uint Id() => bound++;

		// A buffer read as several types is as many variables at the same place
		var sets = new Dictionary<uint, uint>();
		var bindings = new Dictionary<uint, uint>();
		var pointers = new Dictionary<uint, (uint Storage, uint To)>();
		var widths = new Dictionary<uint, uint>();
		var pushed = new HashSet<uint>();
		uint unsigned = 0, vector = 0, pointer = 0;
		var functions = words.Length;
		for ( var i = 5; i < words.Length; i += (int)(words[i] >> 16) )
		{
			if ( words[i] >> 16 == 0 ) return null;
			var op = words[i] & 0xffff;
			if ( op == OpDecorate && words[i + 2] == DescriptorSet ) sets[words[i + 1]] = words[i + 3];
			else if ( op == OpDecorate && words[i + 2] == Binding ) bindings[words[i + 1]] = words[i + 3];
			else if ( op == OpTypePointer ) pointers[words[i + 1]] = (words[i + 2], words[i + 3]);
			else if ( op is OpTypeInt or OpTypeInt + 1 ) widths[words[i + 1]] = words[i + 2];
			else if ( op == OpVariable && words[i + 3] == PushConstant ) pushed.Add( words[i + 2] );
			else if ( op == OpFunction ) { functions = i; break; }

			if ( op == OpTypeInt && words[i + 2] == 32 && words[i + 3] == 0 ) unsigned = words[i + 1];
			if ( op == OpTypeVector && words[i + 2] == unsigned && words[i + 3] == 4 && unsigned != 0 ) vector = words[i + 1];
			if ( op == OpTypePointer && words[i + 2] == Uniform && words[i + 3] == unsigned && unsigned != 0 ) pointer = words[i + 1];
		}

		var aliases = sets.Where( x => set >= 0 && x.Value == set && bindings.GetValueOrDefault( x.Key, uint.MaxValue ) == binding ).Select( x => x.Key ).ToHashSet();
		if ( aliases.Count == 0 && pushed.Count == 0 ) return spirv;
		if ( unsigned == 0 ) return null;

		// New types go before the functions, where all they're made of is known
		var variable = Id();
		var (array, block, blockPointer, length, zero, two, three) = (Id(), Id(), Id(), Id(), Id(), Id(), Id());
		var types = new List<uint>();
		void Add( List<uint> to, uint op, params ReadOnlySpan<uint> operands )
		{
			to.Add( (uint)(operands.Length + 1) << 16 | op );
			foreach ( var operand in operands ) to.Add( operand );
		}

		Add( types, OpConstant, unsigned, zero, 0 );
		if ( aliases.Count > 0 )
		{
			if ( vector == 0 ) Add( types, OpTypeVector, vector = Id(), unsigned, 4 );
			if ( pointer == 0 ) Add( types, OpTypePointer, pointer = Id(), Uniform, unsigned );
			Add( types, OpConstant, unsigned, length, (uint)size / 16 );
			Add( types, OpConstant, unsigned, two, 2 );
			Add( types, OpConstant, unsigned, three, 3 );
			Add( types, OpTypeArray, array, vector, length );
			Add( types, OpTypeStruct, block, array );
			Add( types, OpTypePointer, blockPointer, Uniform, block );
			Add( types, OpVariable, blockPointer, variable, Uniform );
		}

		var decorations = new List<uint>();
		if ( aliases.Count > 0 )
		{
			Add( decorations, OpDecorate, array, ArrayStride, 16 );
			Add( decorations, OpDecorate, block, Block );
			Add( decorations, OpMemberDecorate, block, 0, Offset, 0 );
			Add( decorations, OpDecorate, variable, DescriptorSet, (uint)set );
			Add( decorations, OpDecorate, variable, Binding, (uint)binding );
		}

		// Pointers made from the buffer and the push constant, by what's done with them
		var values = new HashSet<uint>();
		var offsets = new HashSet<uint>();
		for ( var i = functions; i < words.Length; i += (int)(words[i] >> 16) )
		{
			if ( words[i] >> 16 == 0 ) return null;
			if ( (words[i] & 0xffff) is not (OpAccessChain or OpInBoundsAccessChain) ) continue;
			if ( aliases.Contains( words[i + 3] ) ) values.Add( words[i + 2] );
			else if ( pushed.Contains( words[i + 3] ) ) offsets.Add( words[i + 2] );
		}

		var result = new List<uint>( words.Length + 512 );
		result.AddRange( words.AsSpan( 0, 5 ) );
		var decorated = false;
		for ( var i = 5; i < words.Length; )
		{
			var (op, count) = (words[i] & 0xffff, (int)(words[i] >> 16));
			var instruction = words.AsSpan( i, count );
			var at = i;
			i += count;

			if ( !decorated && op is OpDecorate or OpMemberDecorate )
			{
				result.AddRange( decorations );
				decorated = true;
			}

			if ( at == functions ) result.AddRange( types );

			switch ( op )
			{
				case OpEntryPoint:
					{
						// The name's words end with the one that has a zero byte. The variables it uses follow
						var name = 3;
						while ( (instruction[name] & 0xff000000) != 0 ) name++;
						var uses = instruction[(name + 1)..].ToArray().Where( x => !aliases.Contains( x ) ).ToList();
						if ( uses.Count != count - name - 1 ) uses.Add( variable );
						Add( result, op, [.. instruction[1..(name + 1)], .. uses] );
						continue;
					}

				case OpName or OpDecorate when aliases.Contains( instruction[1] ) || values.Contains( instruction[1] ):
				case OpVariable when aliases.Contains( instruction[2] ):
					continue;

				case OpAccessChain or OpInBoundsAccessChain when aliases.Contains( instruction[3] ):
					{
						// Which member, then which value in it
						if ( count != 6 || !pointers.TryGetValue( instruction[1], out var type ) || widths.GetValueOrDefault( type.To ) != 32 ) return null;
						var (row, column) = (Id(), Id());
						Add( result, OpShiftRightLogical, unsigned, row, instruction[5], two );
						Add( result, OpBitwiseAnd, unsigned, column, instruction[5], three );
						Add( result, OpAccessChain, pointer, instruction[2], variable, zero, row, column );
						continue;
					}

				case OpLoad when values.Contains( instruction[3] ):
					{
						var loaded = instruction[1] == unsigned ? instruction[2] : Id();
						Add( result, OpLoad, unsigned, loaded, instruction[3] );
						if ( loaded != instruction[2] ) Add( result, OpBitcast, instruction[1], instruction[2], loaded );
						continue;
					}

				case OpLoad when offsets.Contains( instruction[3] ):
					if ( instruction[1] != unsigned ) return null;
					Add( result, OpCopyObject, unsigned, instruction[2], zero );
					continue;
			}

			// Anything else done with them is something this doesn't know
			if ( at >= functions )
			{
				for ( var k = 1; k < count; k++ )
				{
					if ( op is OpAccessChain or OpInBoundsAccessChain && k > 3 ) break;
					if ( Holds( op ) && (aliases.Contains( instruction[k] ) || values.Contains( instruction[k] )) ) return null;
				}
			}

			result.AddRange( instruction );
		}

		if ( !decorated && aliases.Count > 0 ) return null;
		result[3] = bound;
		return MemoryMarshal.AsBytes( CollectionsMarshal.AsSpan( result ) ).ToArray();
	}

	/// <summary>Whether an instruction's words can be pointers: calls, copies, stores, atomics and the like, not a constant or a branch.</summary>
	static bool Holds( uint op ) => op is 57 or OpLoad or 62 or 63 or OpAccessChain or OpInBoundsAccessChain or 67 or 68 or OpCopyObject or 169 or 245 or >= 227 and <= 242;
}
