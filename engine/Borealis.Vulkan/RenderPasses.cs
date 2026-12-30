using Borealis.Vulkan.Bindings;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Borealis.Vulkan;

/// <summary>
/// Dynamic rendering made of render passes and framebuffers, for drivers without it (<see cref="Device.Vulkan11"/>). Each
/// rendering scope is a render pass of one subpass, kept by its attachments, in a framebuffer that's kept until one of its
/// views goes. Every method can be called on any thread.
/// </summary>
internal sealed unsafe class RenderPasses( VkDeviceApi vk, bool storeNone ) : IDisposable
{
	/// <summary>Eight colour targets and depth.</summary>
	const int MaxAttachments = RenderingTargets.Max;

	readonly record struct Attachment( VkFormat Format, uint Samples, int Load, int Store, VkImageLayout Layout, uint ResolveMode )
	{
		/// <summary>All of it but the format in a word.</summary>
		public ulong Packed => Samples | (ulong)(uint)Load << 8 | (ulong)(uint)Store << 16 | (ulong)ResolveMode << 48 | (Layout == VkImageLayout.ReadOnlyOptimal ? 1ul << 56 : 0);
	}

	/// <summary>What draws the edges of an eye with fewer pixels, or null. Before any pass is made.</summary>
	public DensityMaps Maps { get; set; }

	[InlineArray( MaxAttachments * 2 + 3 )]
	struct Words
	{
		ulong first;
	}

	/// <summary>What a render pass or a framebuffer is made from.</summary>
	struct Key : IEquatable<Key>
	{
		Words words;
		int count;

		public void Add( ulong word ) => words[count++] = word;

		public readonly bool Equals( Key other ) => ((ReadOnlySpan<ulong>)words)[..count].SequenceEqual( ((ReadOnlySpan<ulong>)other.words)[..other.count] );
		public override readonly bool Equals( object other ) => other is Key key && Equals( key );
		public override readonly int GetHashCode()
		{
			var hash = 14695981039346656037ul;
			foreach ( var word in ((ReadOnlySpan<ulong>)words)[..count] ) hash = (hash ^ word) * 1099511628211ul;
			return (int)(hash ^ (hash >> 32));
		}
	}

	readonly ConcurrentDictionary<ulong, (VkFormat Format, uint Samples)> views = new();
	readonly Dictionary<Key, ulong> passes = new();
	readonly Dictionary<Key, (ulong Framebuffer, ulong[] Views)> framebuffers = new();
	readonly Dictionary<ulong, HashSet<Key>> framebuffersOf = new();

	/// <summary>Remember what a rendering scope's view is of.</summary>
	public void Add( ulong view, VkFormat format, int samples ) => views[view] = (format, (uint)Math.Max( samples, 1 ));

	/// <summary>A view is about to be destroyed, with nothing on the GPU using it: its framebuffers go first.</summary>
	public void Remove( ulong view )
	{
		if ( !views.TryRemove( view, out _ ) ) return;

		lock ( framebuffers )
		{
			if ( !framebuffersOf.Remove( view, out var keys ) ) return;

			foreach ( var key in keys )
			{
				framebuffers.Remove( key, out var gone );
				vk.vkDestroyFramebuffer( vk.Device, gone.Framebuffer, null );
				foreach ( var other in gone.Views )
					if ( framebuffersOf.TryGetValue( other, out var others ) ) others.Remove( key );
			}
		}
	}

	/// <summary>A render pass a pipeline drawing to these formats is made with, compatible with every scope on them.</summary>
	public ulong ForPipeline( ReadOnlySpan<VkFormat> colors, VkFormat depth, bool stencil, int samples )
	{
		Span<Attachment> attachments = stackalloc Attachment[MaxAttachments];
		var count = (uint)Math.Max( samples, 1 );
		for ( int i = 0; i < colors.Length; i++ )
			if ( colors[i] != VkFormat.Undefined ) attachments[i] = new Attachment( colors[i], count, (int)LoadOp.Load, (int)StoreOp.Store, VkImageLayout.ColorAttachmentOptimal, 0 );

		if ( depth == VkFormat.Undefined ) return Pass( attachments[..colors.Length], default, false );
		return Pass( attachments[..colors.Length], new Attachment( depth, count, (int)LoadOp.Load, (int)StoreOp.Store, VkImageLayout.DepthStencilAttachmentOptimal, 0 ), stencil );
	}

	/// <summary><c>vkCmdBeginRendering</c>.</summary>
	public void Begin( nint commandBuffer, VkRenderingInfo* info )
	{
		var suspending = (info->flags & Bindings.Vk.RenderingSuspending) != 0;

		Span<Attachment> attachments = stackalloc Attachment[MaxAttachments];
		var targets = stackalloc ulong[MaxAttachments * 2 + 1];
		var clears = stackalloc VkClearValue[MaxAttachments * 2];
		var count = 0;

		Attachment Use( VkRenderingAttachmentInfo* attachment )
		{
			if ( attachment->imageView == 0 ) return default;
			var (format, samples) = views[attachment->imageView];
			clears[count] = attachment->clearValue;
			targets[count++] = attachment->imageView;

			// The scope that resumes this one loads what it drew and resolves it
			var resolve = suspending || attachment->resolveImageView == 0 ? 0 : attachment->resolveMode;
			if ( resolve != 0 )
			{
				clears[count] = default;
				targets[count++] = attachment->resolveImageView;
			}

			var store = suspending || attachment->storeOp == (int)StoreOp.None && !storeNone ? (int)StoreOp.Store : attachment->storeOp;
			return new Attachment( format, samples, attachment->loadOp, store, attachment->imageLayout, resolve );
		}

		var colors = (int)info->colorAttachmentCount;
		for ( int i = 0; i < colors; i++ ) attachments[i] = Use( &info->pColorAttachments[i] );
		var depth = info->pDepthAttachment is null ? default : Use( info->pDepthAttachment );

		var pass = Pass( attachments[..colors], depth, info->pStencilAttachment is not null );
		var cleared = (uint)count;
		if ( Maps is not null && UsesMap( attachments[..colors], depth ) ) targets[count++] = Maps.For( info->renderArea.extent );
		if ( (info->flags & Bindings.Vk.RenderingResuming) != 0 ) WaitForSuspended( commandBuffer );

		var begin = new VkRenderPassBeginInfo
		{
			sType = VkStructureType.RenderPassBeginInfo,
			renderPass = pass,
			framebuffer = Framebuffer( pass, targets, count, info->renderArea.extent, info->layerCount ),
			renderArea = info->renderArea,
			clearValueCount = cleared,
			pClearValues = clears,
		};
		vk.vkCmdBeginRenderPass( commandBuffer, &begin, 0 );
	}

	/// <summary><c>vkCmdEndRendering</c>.</summary>
	public void End( nint commandBuffer ) => vk.vkCmdEndRenderPass( commandBuffer );

	/// <summary>
	/// Suspended and resumed scopes are one render pass with dynamic rendering, ordered by themselves. Here they're two on the
	/// same targets, so the second waits for the first.
	/// </summary>
	void WaitForSuspended( nint commandBuffer )
	{
		const ulong Stages = (ulong)(PipelineStage.ColorTargetOutput | PipelineStage.EarlyFragmentTests | PipelineStage.LateFragmentTests);
		const ulong Writes = (ulong)(MemoryAccess.ColorTargetWrite | MemoryAccess.DepthTargetWrite);
		var barrier = new VkMemoryBarrier2
		{
			sType = VkStructureType.MemoryBarrier2,
			srcStageMask = Stages,
			srcAccessMask = Writes,
			dstStageMask = Stages,
			dstAccessMask = Writes | (ulong)(MemoryAccess.ColorTargetRead | MemoryAccess.DepthTargetRead),
		};
		var info = new VkDependencyInfo { sType = VkStructureType.DependencyInfo, memoryBarrierCount = 1, pMemoryBarriers = &barrier };
		vk.vkCmdPipelineBarrier2( commandBuffer, &info );
	}

	static bool UsesMap( ReadOnlySpan<Attachment> colors, in Attachment depth ) => colors.Length > 0 && DensityMaps.Uses( [colors[0].Format], depth.Format );

	ulong Pass( ReadOnlySpan<Attachment> colors, in Attachment depth, bool stencil )
	{
		var key = new Key();
		key.Add( (uint)colors.Length | (stencil ? 1ul << 8 : 0) );
		foreach ( ref readonly var color in colors )
		{
			key.Add( (uint)color.Format );
			key.Add( color.Packed );
		}
		key.Add( (uint)depth.Format );
		key.Add( depth.Packed );

		lock ( passes )
		{
			if ( !passes.TryGetValue( key, out var pass ) ) passes[key] = pass = MakePass( colors, depth, stencil );
			return pass;
		}
	}

	ulong MakePass( ReadOnlySpan<Attachment> colors, in Attachment depth, bool stencil )
	{
		var descriptions = stackalloc VkAttachmentDescription2[MaxAttachments * 2 + 1];
		var references = stackalloc VkAttachmentReference2[MaxAttachments];
		var resolves = stackalloc VkAttachmentReference2[MaxAttachments];
		var count = 0u;
		var resolvesColor = false;

		VkAttachmentReference2 Reference( in Attachment attachment, bool resolve, bool hasStencil )
		{
			var reference = new VkAttachmentReference2 { sType = VkStructureType.AttachmentReference2, attachment = VkAttachmentReference2.Unused };
			if ( attachment.Format == VkFormat.Undefined || resolve && attachment.ResolveMode == 0 ) return reference;

			var layout = resolve && attachment.Layout == VkImageLayout.ReadOnlyOptimal ? VkImageLayout.DepthStencilAttachmentOptimal : attachment.Layout;
			var (load, store) = resolve ? ((int)LoadOp.DontCare, (int)StoreOp.Store) : (attachment.Load, attachment.Store);
			descriptions[count] = new VkAttachmentDescription2
			{
				sType = VkStructureType.AttachmentDescription2,
				format = attachment.Format,
				samples = resolve ? 1 : attachment.Samples,
				loadOp = load,
				storeOp = store,
				stencilLoadOp = hasStencil ? load : (int)LoadOp.DontCare,
				stencilStoreOp = hasStencil ? store : (int)StoreOp.DontCare,
				initialLayout = layout,
				finalLayout = layout,
			};
			(reference.attachment, reference.layout) = (count++, layout);
			return reference;
		}

		// In the order Begin gives the views
		for ( int i = 0; i < colors.Length; i++ )
		{
			references[i] = Reference( colors[i], resolve: false, hasStencil: false );
			resolves[i] = Reference( colors[i], resolve: true, hasStencil: false );
			resolvesColor |= colors[i].ResolveMode != 0;
		}
		var depthReference = Reference( depth, resolve: false, stencil );
		var depthResolve = Reference( depth, resolve: true, stencil );

		var resolveDepth = new VkSubpassDescriptionDepthStencilResolve
		{
			sType = VkStructureType.SubpassDescriptionDepthStencilResolve,
			depthResolveMode = depth.ResolveMode,
			stencilResolveMode = stencil ? depth.ResolveMode : 0,
			pDepthStencilResolveAttachment = &depthResolve,
		};
		var subpass = new VkSubpassDescription2
		{
			sType = VkStructureType.SubpassDescription2,
			pNext = depth.ResolveMode != 0 ? &resolveDepth : null,
			pipelineBindPoint = Bindings.Vk.BindPointGraphics,
			colorAttachmentCount = (uint)colors.Length,
			pColorAttachments = references,
			pResolveAttachments = resolvesColor ? resolves : null,
			pDepthStencilAttachment = depth.Format != VkFormat.Undefined ? &depthReference : null,
		};
		var info = new VkRenderPassCreateInfo2 { sType = VkStructureType.RenderPassCreateInfo2, attachmentCount = count, pAttachments = descriptions, subpassCount = 1, pSubpasses = &subpass };

		// Read by the pass rather than drawn to, after everything Begin gives a view of
		var map = new DensityMaps.PassMap( count );
		if ( Maps is not null && UsesMap( colors, depth ) )
		{
			descriptions[info.attachmentCount++] = new VkAttachmentDescription2
			{
				sType = VkStructureType.AttachmentDescription2,
				format = DensityMaps.Format,
				samples = 1,
				loadOp = (int)LoadOp.Load,
				storeOp = (int)StoreOp.DontCare,
				stencilLoadOp = (int)LoadOp.DontCare,
				stencilStoreOp = (int)StoreOp.DontCare,
				initialLayout = DensityMaps.Layout,
				finalLayout = DensityMaps.Layout,
			};
			info.pNext = &map;
		}

		ulong pass;
		vk.vkCreateRenderPass2( vk.Device, &info, null, &pass ).Check( "vkCreateRenderPass2" );
		return pass;
	}

	ulong Framebuffer( ulong pass, ulong* targets, int count, VkExtent2D size, uint layers )
	{
		var key = new Key();
		key.Add( pass );
		key.Add( (ulong)size.width << 32 | size.height );
		for ( int i = 0; i < count; i++ ) key.Add( targets[i] );

		lock ( framebuffers )
		{
			if ( framebuffers.TryGetValue( key, out var made ) ) return made.Framebuffer;

			var info = new VkFramebufferCreateInfo
			{
				sType = VkStructureType.FramebufferCreateInfo,
				renderPass = pass,
				attachmentCount = (uint)count,
				pAttachments = targets,
				width = size.width,
				height = size.height,
				layers = layers,
			};
			ulong framebuffer;
			vk.vkCreateFramebuffer( vk.Device, &info, null, &framebuffer ).Check( "vkCreateFramebuffer" );
			framebuffers[key] = (framebuffer, new ReadOnlySpan<ulong>( targets, count ).ToArray());
			for ( int i = 0; i < count; i++ )
			{
				if ( !framebuffersOf.TryGetValue( targets[i], out var keys ) ) framebuffersOf[targets[i]] = keys = [];
				keys.Add( key );
			}
			return framebuffer;
		}
	}

	/// <summary>At shutdown, with the GPU idle.</summary>
	public void Dispose()
	{
		foreach ( var (framebuffer, _) in framebuffers.Values ) vk.vkDestroyFramebuffer( vk.Device, framebuffer, null );
		foreach ( var pass in passes.Values ) vk.vkDestroyRenderPass( vk.Device, pass, null );
		framebuffers.Clear();
		framebuffersOf.Clear();
		passes.Clear();
		Maps?.Dispose();
	}
}
