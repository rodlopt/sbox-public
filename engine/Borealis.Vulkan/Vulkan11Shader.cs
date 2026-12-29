using System.Runtime.InteropServices;
using System.Text;

namespace Borealis.Vulkan;

/// <summary>
/// Rewrites compiled shaders for a Vulkan 1.1 driver (<see cref="Device.Vulkan11"/>), which takes SPIR-V up to 1.4 (with
/// VK_KHR_spirv_1_4) and can have as few as four descriptor sets. What 1.5 and 1.6 made part of SPIR-V is declared as the
/// extension it was before, and the bindless and view sets move into the two sets no shader of s&amp;box's uses.
/// </summary>
internal static class Vulkan11Shader
{
	/// <summary>How many sets a pipeline layout has.</summary>
	public const int SetCount = 4;

	/// <summary>How far down the bindless and view sets move.</summary>
	const int SetShift = ShaderAbi.SetCount - SetCount;

	const uint Version14 = 0x00010400;
	const int HeaderWords = 5;
	const uint OpSource = 3, OpExtension = 10, OpCapability = 17, OpDecorate = 71, OpTerminateInvocation = 4416;
	const uint DecorationDescriptorSet = 34;
	const uint ShaderLayer = 69, ShaderViewportIndex = 70, ShaderViewportIndexLayer = 5254;

	/// <summary>The set of a Vulkan 1.1 layout that <paramref name="set"/> (<see cref="ShaderAbi"/>) is.</summary>
	public static int SetOf( int set ) => set >= ShaderAbi.BindlessSet ? set - SetShift : set;

	/// <summary>The extension a capability needs declared before SPIR-V 1.5 or 1.6, or null.</summary>
	static string ExtensionOf( uint capability ) => capability switch
	{
		ShaderViewportIndexLayer => "SPV_EXT_shader_viewport_index_layer",
		>= 4448 and <= 4450 => "SPV_KHR_8bit_storage",
		>= 5301 and <= 5312 => "SPV_EXT_descriptor_indexing",
		5345 or 5346 => "SPV_KHR_vulkan_memory_model",
		5347 => "SPV_KHR_physical_storage_buffer",
		5379 => "SPV_EXT_demote_to_helper_invocation",
		_ => null,
	};

	/// <summary>The shader for a Vulkan 1.1 driver.</summary>
	public static byte[] Convert( ReadOnlySpan<byte> spirv, string name )
	{
		var words = MemoryMarshal.Cast<byte, uint>( spirv );
		var newer = words[1] > Version14;
		var result = new List<uint>( words.Length + 32 );
		result.AddRange( words[..HeaderWords] );
		if ( newer ) result[1] = Version14;

		var capabilities = new HashSet<uint>();
		var declared = new HashSet<string>();
		var needed = new SortedSet<string>( StringComparer.Ordinal );
		if ( newer && Uses( words, OpTerminateInvocation ) ) needed.Add( "SPV_KHR_terminate_invocation" );

		// Capabilities come first, then extensions
		var extensionsAt = HeaderWords;
		for ( int i = HeaderWords; i < words.Length; )
		{
			var (op, count) = (words[i] & 0xFFFF, (int)(words[i] >> 16));
			if ( count == 0 || i + count > words.Length ) throw new ArgumentException( $"Shader {name} isn't valid SPIR-V" );
			var instruction = words.Slice( i, count );
			i += count;

			// Only for debuggers, and it names a language (Slang) older tools don't know
			if ( op == OpSource ) continue;

			if ( op == OpCapability )
			{
				var capability = instruction[1];
				if ( newer && capability is ShaderLayer or ShaderViewportIndex ) capability = ShaderViewportIndexLayer;
				if ( newer && ExtensionOf( capability ) is { } extension ) needed.Add( extension );
				if ( capabilities.Add( capability ) ) result.AddRange( [instruction[0], capability] );
				extensionsAt = result.Count;
				continue;
			}

			if ( op == OpExtension )
			{
				var text = MemoryMarshal.AsBytes( instruction[1..] );
				declared.Add( Encoding.UTF8.GetString( text[..text.IndexOf( (byte)0 )] ) );
			}

			result.AddRange( instruction );
			if ( op != OpDecorate || instruction[2] != DecorationDescriptorSet ) continue;

			var set = (int)instruction[3];
			if ( set >= ShaderAbi.BindlessSet - SetShift && set < ShaderAbi.BindlessSet || set >= ShaderAbi.SetCount )
				throw new GpuException( $"Shader {name} uses descriptor set {set}, which a Vulkan 1.1 device has no room for" );
			result[^1] = (uint)SetOf( set );
		}

		needed.ExceptWith( declared );
		var added = new List<uint>();
		foreach ( var extension in needed )
		{
			var text = new uint[extension.Length / 4 + 1];
			Encoding.UTF8.GetBytes( extension, MemoryMarshal.AsBytes( text.AsSpan() ) );
			added.Add( ((uint)(text.Length + 1) << 16) | OpExtension );
			added.AddRange( text );
		}

		result.InsertRange( extensionsAt, added );
		return MemoryMarshal.AsBytes( CollectionsMarshal.AsSpan( result ) ).ToArray();
	}

	static bool Uses( ReadOnlySpan<uint> words, uint op )
	{
		for ( int i = HeaderWords; i < words.Length; i += Math.Max( (int)(words[i] >> 16), 1 ) )
			if ( (words[i] & 0xFFFF) == op ) return true;

		return false;
	}
}
