using System.Linq;
using Borealis.Vulkan.Bindings;

namespace Borealis.Vulkan;

// Running on a Vulkan 1.1 or 1.2 driver that has what Borealis.Vulkan needs of 1.3 as extensions, as phones and headsets of
// 2020 do (Quest 2). Dynamic rendering, which few of them have, is made of render passes (RenderPasses), and shaders are
// rewritten as they're loaded (Vulkan11Shader).
public sealed unsafe partial class Device
{
	/// <summary>Whether the device is used as a Vulkan 1.1 one, with extensions for what's newer.</summary>
	public bool Vulkan11 { get; private set; }

	/// <summary>
	/// Whether pipelines have their culling, depth and stencil state built in rather than set as they're bound. Needs each
	/// made whole: parts are shared by pipelines with different state.
	/// </summary>
	internal bool FixedRenderState => fixedRenderState && !pipelineLibraries;

	bool fixedRenderState;
	bool usesDensityMaps;

	/// <summary>What rendering scopes are made of without dynamic rendering; null with it.</summary>
	internal RenderPasses RenderPasses { get; private set; }

	/// <summary>Whether the edges of a headset's eyes can be drawn with fewer pixels (<see cref="DeviceOptions.CoarserEdges"/>).</summary>
	public bool DrawsCoarserEdges => RenderPasses?.Maps is not null;

	/// <summary>Whether they are, from the next pass on. True from the start where they can be.</summary>
	public bool CoarserEdges
	{
		get => RenderPasses?.Maps is { Coarser: true };
		set
		{
			if ( RenderPasses?.Maps is { } maps ) maps.Coarser = value;
		}
	}

	/// <summary>
	/// Draw the edges of targets of this size with fewer pixels, where the lenses of a headset blur them. An eye looks straight
	/// ahead <paramref name="center"/> beside the middle of its picture, 1 being its edge. Waits for the GPU the first time
	/// for a size. Does nothing without <see cref="DrawsCoarserEdges"/>.
	/// </summary>
	public void SetEye( int width, int height, float center ) => RenderPasses?.Maps?.SetEye( (uint)width, (uint)height, center );

	/// <summary>
	/// The struct an extension's features are in (<paramref name="Extension"/> null: Vulkan 1.1's own), and where each is in
	/// the features struct of the version that took it in, -1 for one Borealis.Vulkan doesn't use.
	/// </summary>
	readonly record struct ExtensionFeatures( string Extension, VkStructureType Type, int Version, params int[] Fields );

	static readonly ExtensionFeatures[] vulkan11Features =
	[
		new( null, VkStructureType.PhysicalDeviceShaderDrawParametersFeatures, 11, VkPhysicalDeviceVulkan11Features.ShaderDrawParameters ),
		// Vulkan 1.2's has these twenty in the same order
		new( "VK_EXT_descriptor_indexing", VkStructureType.PhysicalDeviceDescriptorIndexingFeatures, 12, [.. Enumerable.Range( VkPhysicalDeviceVulkan12Features.DescriptorIndexing + 1, 20 )] ),
		new( "VK_KHR_shader_float16_int8", VkStructureType.PhysicalDeviceShaderFloat16Int8Features, 12, VkPhysicalDeviceVulkan12Features.ShaderFloat16, VkPhysicalDeviceVulkan12Features.ShaderInt8 ),
		new( "VK_EXT_scalar_block_layout", VkStructureType.PhysicalDeviceScalarBlockLayoutFeatures, 12, VkPhysicalDeviceVulkan12Features.ScalarBlockLayout ),
		new( "VK_KHR_uniform_buffer_standard_layout", VkStructureType.PhysicalDeviceUniformBufferStandardLayoutFeatures, 12, VkPhysicalDeviceVulkan12Features.UniformBufferStandardLayout ),
		new( "VK_KHR_separate_depth_stencil_layouts", VkStructureType.PhysicalDeviceSeparateDepthStencilLayoutsFeatures, 12, VkPhysicalDeviceVulkan12Features.SeparateDepthStencilLayouts ),
		new( "VK_EXT_host_query_reset", VkStructureType.PhysicalDeviceHostQueryResetFeatures, 12, VkPhysicalDeviceVulkan12Features.HostQueryReset ),
		new( "VK_KHR_timeline_semaphore", VkStructureType.PhysicalDeviceTimelineSemaphoreFeatures, 12, VkPhysicalDeviceVulkan12Features.TimelineSemaphore ),
		new( "VK_KHR_buffer_device_address", VkStructureType.PhysicalDeviceBufferDeviceAddressFeatures, 12, VkPhysicalDeviceVulkan12Features.BufferDeviceAddress ),
		new( "VK_KHR_vulkan_memory_model", VkStructureType.PhysicalDeviceVulkanMemoryModelFeatures, 12, VkPhysicalDeviceVulkan12Features.VulkanMemoryModel, VkPhysicalDeviceVulkan12Features.VulkanMemoryModelDeviceScope ),
		new( "VK_EXT_shader_demote_to_helper_invocation", VkStructureType.PhysicalDeviceShaderDemoteToHelperInvocationFeatures, 13, VkPhysicalDeviceVulkan13Features.ShaderDemoteToHelperInvocation ),
		new( "VK_KHR_shader_terminate_invocation", VkStructureType.PhysicalDeviceShaderTerminateInvocationFeatures, 13, VkPhysicalDeviceVulkan13Features.ShaderTerminateInvocation ),
		new( "VK_EXT_subgroup_size_control", VkStructureType.PhysicalDeviceSubgroupSizeControlFeatures, 13, VkPhysicalDeviceVulkan13Features.SubgroupSizeControl ),
		new( "VK_KHR_synchronization2", VkStructureType.PhysicalDeviceSynchronization2Features, 13, VkPhysicalDeviceVulkan13Features.Synchronization2 ),
		// Part of 1.3 without a feature to ask for
		new( "VK_EXT_extended_dynamic_state", VkStructureType.PhysicalDeviceExtendedDynamicStateFeaturesExt, 0, 0 ),
		new( "VK_EXT_extended_dynamic_state2", VkStructureType.PhysicalDeviceExtendedDynamicState2FeaturesExt, 0, 1 ),
	];

	/// <summary>The extensions without features of their own a Vulkan 1.1 device must have.</summary>
	static readonly string[] vulkan11Extensions = ["VK_KHR_create_renderpass2", "VK_KHR_depth_stencil_resolve", "VK_KHR_shader_float_controls", "VK_KHR_spirv_1_4"];

	/// <summary>Those used where the device has them.</summary>
	static readonly string[] vulkan11OptionalExtensions = ["VK_KHR_draw_indirect_count", "VK_KHR_image_format_list", "VK_KHR_driver_properties", "VK_EXT_shader_viewport_index_layer", "VK_EXT_load_store_op_none", "VK_QCOM_render_pass_store_ops"];

	const int DynamicStates = 2;

	/// <summary>
	/// Read what the device supports into the features structs of Vulkan 1.1, 1.2 and 1.3, from the extensions' own structs.
	/// Returns whether it has both extended dynamic states.
	/// </summary>
	bool ReadVulkan11Features( nint device, HashSet<string> extensions, VkPhysicalDeviceFeatures* core, uint* v11, uint* v12, uint* v13 )
	{
		var structs = stackalloc VkExtensionFeatures[vulkan11Features.Length];
		void* next = null;
		for ( int i = 0; i < vulkan11Features.Length; i++ )
		{
			structs[i] = new VkExtensionFeatures { sType = vulkan11Features[i].Type, pNext = next };
			if ( vulkan11Features[i].Extension is null || extensions.Contains( vulkan11Features[i].Extension ) ) next = &structs[i];
		}

		var query = new VkPhysicalDeviceFeatures2 { sType = VkStructureType.PhysicalDeviceFeatures2, pNext = next };
		Instance.vkGetPhysicalDeviceFeatures2( device, &query );
		*core = query.features;

		var states = stackalloc uint[DynamicStates];
		for ( int i = 0; i < vulkan11Features.Length; i++ )
		{
			var (version, fields) = (vulkan11Features[i].Version, vulkan11Features[i].Fields);
			var into = version switch { 11 => v11, 12 => v12, 13 => v13, _ => states };
			for ( int f = 0; f < fields.Length; f++ ) into[fields[f]] = structs[i].values[f];
		}

		v12[VkPhysicalDeviceVulkan12Features.DescriptorIndexing] = extensions.Contains( "VK_EXT_descriptor_indexing" ) ? 1u : 0;
		v12[VkPhysicalDeviceVulkan12Features.DrawIndirectCount] = extensions.Contains( "VK_KHR_draw_indirect_count" ) ? 1u : 0;
		return states[0] != 0 && states[1] != 0;
	}

	/// <summary>What a GPU used as a Vulkan 1.1 one lacks, by name, comma separated: empty when it has it all.</summary>
	string MissingOnVulkan11( nint device, uint apiVersion )
	{
		if ( apiVersion < Bindings.Vk.ApiVersion11 ) return "Vulkan 1.1";

		var extensions = DeviceExtensions( device );
		var missing = vulkan11Extensions.Where( x => !extensions.Contains( x ) ).ToList();

		var v11 = new VkPhysicalDeviceVulkan11Features();
		var v12 = new VkPhysicalDeviceVulkan12Features();
		var v13 = new VkPhysicalDeviceVulkan13Features();
		VkPhysicalDeviceFeatures core;
		if ( !ReadVulkan11Features( device, extensions, &core, v11.values, v12.values, v13.values ) ) missing.Add( "extendedDynamicState2" );
		AddMissing( missing, v12, v13 );
		return string.Join( ", ", missing );
	}

	/// <summary>
	/// Turn the features on that the structs of Vulkan 1.1, 1.2 and 1.3 have on, in the extensions' own structs and with the
	/// extensions. Returns the chain of them, which ends with <paramref name="next"/>.
	/// </summary>
	void* EnableVulkan11Features( VkExtensionFeatures* structs, List<string> extensions, uint* v11, uint* v12, uint* v13, void* next )
	{
		void Extension( string name )
		{
			if ( !extensions.Contains( name ) ) extensions.Add( name );
		}

		foreach ( var name in vulkan11Extensions ) Extension( name );
		foreach ( var name in vulkan11OptionalExtensions ) if ( deviceExtensions.Contains( name ) ) Extension( name );

		var states = stackalloc uint[DynamicStates] { 1, 1 };
		for ( int i = 0; i < vulkan11Features.Length; i++ )
		{
			var (extension, type, version, fields) = vulkan11Features[i];
			var from = version switch { 11 => v11, 12 => v12, 13 => v13, _ => states };
			structs[i] = new VkExtensionFeatures { sType = type, pNext = next };
			var any = false;
			for ( int f = 0; f < fields.Length; f++ )
			{
				structs[i].values[f] = from[fields[f]];
				any |= from[fields[f]] != 0;
			}

			if ( !any ) continue;
			next = &structs[i];
			if ( extension is not null ) Extension( extension );
		}

		return next;
	}

	/// <summary>Destroy an image view, with nothing on the GPU using it.</summary>
	void DestroyImageView( ulong view )
	{
		RenderPasses?.Remove( view );
		Vk.vkDestroyImageView( Vk.Device, view, null );
	}
}
