using Borealis.Vulkan.Bindings;

namespace Borealis.Vulkan;

/// <summary>
/// Draws the edges of an eye's picture with fewer pixels, where a headset's lenses blur it anyway (VK_EXT_fragment_density_map).
/// A map says how many pixels each part of a target is drawn with. Every pass that draws an eye's surfaces has one, as pipelines
/// are made for passes with or without: other sizes than <see cref="SetEye"/>'s get one that says all of them.
/// </summary>
internal sealed unsafe class DensityMaps : IDisposable
{
	public const string Extension = "VK_EXT_fragment_density_map";

	const VkStructureType Features = (VkStructureType)1000218000, Properties = (VkStructureType)1000218001, PassInfo = (VkStructureType)1000218002;
	const uint ImageUsage = 0x200, FormatFeature = 0x1000000;
	const ulong ReadStage = 0x800000, ReadAccess = 0x1000000;

	/// <summary>The layout a map is read in.</summary>
	public const VkImageLayout Layout = (VkImageLayout)1000218000;

	public const VkFormat Format = VkFormat.R8G8Unorm;

	/// <summary>The largest target, for the map that says all pixels.</summary>
	const int LargestTarget = 8192;

	/// <summary>VkPhysicalDeviceFragmentDensityMapPropertiesEXT.</summary>
	struct MapProperties
	{
		public VkStructureType sType;
		public void* pNext;
		public VkExtent2D smallest, largest;
		public uint invocations;
	}

	/// <summary>VkRenderPassFragmentDensityMapCreateInfoEXT.</summary>
	public struct PassMap
	{
		public VkStructureType sType;
		public void* pNext;
		public uint attachment;
		public VkImageLayout layout;

		public PassMap( uint map ) => (sType, attachment, layout) = (PassInfo, map, Layout);
	}

	readonly Device device;
	readonly VkPhysicalDeviceMemoryProperties memory;
	readonly VkExtent2D texel;
	readonly List<(ulong Image, ulong Memory, ulong View)> images = [];
	readonly Dictionary<(uint, uint), ulong> eyes = new();
	readonly ulong all;
	volatile bool coarser = true;

	/// <summary>Whether the edges are drawn with fewer pixels now. Takes effect with the next pass.</summary>
	public bool Coarser { get => coarser; set => coarser = value; }

	/// <summary>
	/// Whether a GPU can do it on images that are otherwise as any other, which everything that reads them needs.
	/// </summary>
	public static bool Supported( VkInstanceApi instance, nint gpu, HashSet<string> extensions )
	{
		if ( !extensions.Contains( Extension ) ) return false;

		var features = new VkExtensionFeatures { sType = Features };
		var query = new VkPhysicalDeviceFeatures2 { sType = VkStructureType.PhysicalDeviceFeatures2, pNext = &features };
		instance.vkGetPhysicalDeviceFeatures2( gpu, &query );

		VkFormatProperties format;
		instance.vkGetPhysicalDeviceFormatProperties( gpu, Format, &format );
		return features.values[0] != 0 && features.values[2] != 0 && (format.optimalTilingFeatures & FormatFeature) != 0;
	}

	/// <summary>Ask for what <see cref="Supported"/> found, in front of a device's other features.</summary>
	public static void Enable( VkExtensionFeatures* features, void* next )
	{
		*features = new VkExtensionFeatures { sType = Features, pNext = next };
		features->values[0] = features->values[2] = 1;
	}

	public DensityMaps( Device device, VkInstanceApi instance, nint gpu, in VkPhysicalDeviceMemoryProperties memory )
	{
		(this.device, this.memory) = (device, memory);
		var properties = new MapProperties { sType = Properties };
		var query = new VkPhysicalDeviceProperties2 { sType = VkStructureType.PhysicalDeviceProperties2, pNext = &properties };
		instance.vkGetPhysicalDeviceProperties2( gpu, &query );
		texel = new VkExtent2D
		{
			width = Math.Clamp( 32, Math.Max( properties.smallest.width, 1 ), Math.Max( properties.largest.width, 1 ) ),
			height = Math.Clamp( 32, Math.Max( properties.smallest.height, 1 ), Math.Max( properties.largest.height, 1 ) ),
		};

		var (width, height) = MapSize( LargestTarget, LargestTarget );
		var full = new byte[width * height * 2];
		Array.Fill( full, (byte)255 );
		all = Make( width, height, full );
	}

	(uint, uint) MapSize( uint width, uint height ) => ((width + texel.width - 1) / texel.width, (height + texel.height - 1) / texel.height);

	/// <summary>
	/// Draw the edges of targets this large with fewer pixels. <paramref name="center"/> is how far beside the middle an eye
	/// looks straight ahead, from 0 to 1 at the edge: one eye to the left and the other to the right, and both share the map.
	/// </summary>
	public void SetEye( uint width, uint height, float center )
	{
		lock ( eyes )
		{
			if ( eyes.ContainsKey( (width, height) ) ) return;

			var (across, down) = MapSize( width, height );
			var map = new byte[across * down * 2];
			for ( uint y = 0; y < down; y++ )
				for ( uint x = 0; x < across; x++ )
				{
					var (u, v) = ((x + 0.5f) * texel.width / width * 2 - 1, (y + 0.5f) * texel.height / height * 2 - 1);
					u = Math.Max( Math.Abs( u ) - center, 0 );
					var density = (u * u + v * v) switch { < 0.6f * 0.6f => 255, < 1 => 127, _ => 63 };
					map[(y * across + x) * 2] = map[(y * across + x) * 2 + 1] = (byte)density;
				}

			eyes[(width, height)] = Make( across, down, map );
		}
	}

	/// <summary>The map for a target of a size.</summary>
	public ulong For( VkExtent2D size )
	{
		if ( !coarser ) return all;
		lock ( eyes ) return eyes.TryGetValue( (size.width, size.height), out var map ) ? map : all;
	}

	/// <summary>
	/// Whether passes drawing to these have a map: what surfaces are drawn to on a phone (R11G11B10F), with depth.
	/// </summary>
	public static bool Uses( ReadOnlySpan<VkFormat> colors, VkFormat depth ) => colors.Length > 0 && colors[0] == VkFormat.B10G11R11UfloatPack32 && depth != VkFormat.Undefined;

	/// <summary>
	/// A map with <paramref name="texels"/> in it. It has to be done before a pass that reads it is recorded, so this waits for
	/// the GPU: there are only as many as sizes an eye has had.
	/// </summary>
	ulong Make( uint width, uint height, byte[] texels )
	{
		var vk = device.Vk;
		ulong image, view, imageMemory, buffer, bufferMemory, pool;
		var imageInfo = new VkImageCreateInfo
		{
			sType = VkStructureType.ImageCreateInfo,
			imageType = 1,
			format = Format,
			extent = new VkExtent3D { width = width, height = height, depth = 1 },
			mipLevels = 1,
			arrayLayers = 1,
			samples = 1,
			usage = ImageUsage | Bindings.Vk.ImageTransferDst,
		};
		vk.vkCreateImage( vk.Device, &imageInfo, null, &image ).Check( "vkCreateImage (density map)" );
		VkMemoryRequirements needs;
		vk.vkGetImageMemoryRequirements( vk.Device, image, &needs );
		imageMemory = Allocate( needs, 0x1 );
		vk.vkBindImageMemory( vk.Device, image, imageMemory, 0 ).Check( "vkBindImageMemory (density map)" );

		var viewInfo = new VkImageViewCreateInfo
		{
			sType = VkStructureType.ImageViewCreateInfo,
			image = image,
			viewType = Bindings.Vk.ViewType2D,
			format = Format,
			subresourceRange = new VkImageSubresourceRange { aspectMask = Bindings.Vk.AspectColor, levelCount = 1, layerCount = 1 },
		};
		vk.vkCreateImageView( vk.Device, &viewInfo, null, &view ).Check( "vkCreateImageView (density map)" );
		images.Add( (image, imageMemory, view) );

		const uint transferSource = 0x1, visible = 0x2, coherent = 0x4;
		var bufferInfo = new VkBufferCreateInfo { sType = VkStructureType.BufferCreateInfo, size = (ulong)texels.Length, usage = transferSource };
		vk.vkCreateBuffer( vk.Device, &bufferInfo, null, &buffer ).Check( "vkCreateBuffer (density map)" );
		vk.vkGetBufferMemoryRequirements( vk.Device, buffer, &needs );
		bufferMemory = Allocate( needs, visible | coherent );
		vk.vkBindBufferMemory( vk.Device, buffer, bufferMemory, 0 ).Check( "vkBindBufferMemory (density map)" );
		void* mapped;
		vk.vkMapMemory( vk.Device, bufferMemory, 0, (ulong)texels.Length, 0, &mapped ).Check( "vkMapMemory (density map)" );
		texels.CopyTo( new Span<byte>( mapped, texels.Length ) );

		var queue = device.QueueFor( QueueType.Graphics );
		var poolInfo = new VkCommandPoolCreateInfo { sType = VkStructureType.CommandPoolCreateInfo, queueFamilyIndex = queue.Family };
		vk.vkCreateCommandPool( vk.Device, &poolInfo, null, &pool ).Check( "vkCreateCommandPool (density map)" );
		var listInfo = new VkCommandBufferAllocateInfo { sType = VkStructureType.CommandBufferAllocateInfo, commandPool = pool, commandBufferCount = 1 };
		nint list;
		vk.vkAllocateCommandBuffers( vk.Device, &listInfo, &list ).Check( "vkAllocateCommandBuffers (density map)" );
		var begin = new VkCommandBufferBeginInfo { sType = VkStructureType.CommandBufferBeginInfo, flags = 1 };
		vk.vkBeginCommandBuffer( list, &begin ).Check( "vkBeginCommandBuffer (density map)" );
		const ulong copyStage = (ulong)PipelineStage.Transfer, copyWrite = (ulong)MemoryAccess.TransferWrite;
		Barrier( list, image, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, 0, 0, copyStage, copyWrite );
		var copy = new VkBufferImageCopy { imageSubresource = new VkImageSubresourceLayers { aspectMask = Bindings.Vk.AspectColor, layerCount = 1 }, imageExtent = imageInfo.extent };
		vk.vkCmdCopyBufferToImage( list, buffer, image, VkImageLayout.TransferDstOptimal, 1, &copy );
		Barrier( list, image, VkImageLayout.TransferDstOptimal, Layout, copyStage, copyWrite, ReadStage, ReadAccess );
		vk.vkEndCommandBuffer( list ).Check( "vkEndCommandBuffer (density map)" );

		var commands = new VkCommandBufferSubmitInfo { sType = VkStructureType.CommandBufferSubmitInfo, commandBuffer = list };
		var submit = new VkSubmitInfo2 { sType = VkStructureType.SubmitInfo2, commandBufferInfoCount = 1, pCommandBufferInfos = &commands };
		lock ( queue.HandleLock )
		{
			vk.vkQueueSubmit2( queue.Handle, 1, &submit, 0 ).Check( "vkQueueSubmit2 (density map)" );
			vk.vkQueueWaitIdle( queue.Handle ).Check( "vkQueueWaitIdle (density map)" );
		}

		vk.vkDestroyCommandPool( vk.Device, pool, null );
		vk.vkDestroyBuffer( vk.Device, buffer, null );
		vk.vkFreeMemory( vk.Device, bufferMemory, null );
		return view;
	}

	void Barrier( nint list, ulong image, VkImageLayout from, VkImageLayout to, ulong fromStage, ulong fromAccess, ulong toStage, ulong toAccess )
	{
		var barrier = new VkImageMemoryBarrier2
		{
			sType = VkStructureType.ImageMemoryBarrier2,
			srcStageMask = fromStage,
			srcAccessMask = fromAccess,
			dstStageMask = toStage,
			dstAccessMask = toAccess,
			oldLayout = from,
			newLayout = to,
			srcQueueFamilyIndex = uint.MaxValue,
			dstQueueFamilyIndex = uint.MaxValue,
			image = image,
			subresourceRange = new VkImageSubresourceRange { aspectMask = Bindings.Vk.AspectColor, levelCount = 1, layerCount = 1 },
		};
		var info = new VkDependencyInfo { sType = VkStructureType.DependencyInfo, imageMemoryBarrierCount = 1, pImageMemoryBarriers = &barrier };
		device.Vk.vkCmdPipelineBarrier2( list, &info );
	}

	ulong Allocate( in VkMemoryRequirements needs, uint properties )
	{
		for ( int i = 0; i < memory.memoryTypeCount; i++ )
		{
			if ( (needs.memoryTypeBits & 1u << i) == 0 || (memory.Type( i ).propertyFlags & properties) != properties ) continue;

			var info = new VkMemoryAllocateInfo { sType = VkStructureType.MemoryAllocateInfo, allocationSize = needs.size, memoryTypeIndex = (uint)i };
			ulong allocated;
			device.Vk.vkAllocateMemory( device.Vk.Device, &info, null, &allocated ).Check( "vkAllocateMemory (density map)" );
			return allocated;
		}

		throw new GpuException( "No memory for a density map" );
	}

	/// <summary>At shutdown, with the GPU idle and the framebuffers gone.</summary>
	public void Dispose()
	{
		var vk = device.Vk;
		foreach ( var (image, imageMemory, view) in images )
		{
			vk.vkDestroyImageView( vk.Device, view, null );
			vk.vkDestroyImage( vk.Device, image, null );
			vk.vkFreeMemory( vk.Device, imageMemory, null );
		}

		images.Clear();
		eyes.Clear();
	}
}
