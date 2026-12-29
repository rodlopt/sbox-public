using System.Runtime.InteropServices;

namespace Borealis.Vulkan.Bindings;

// VK_KHR_create_renderpass2 and VK_KHR_depth_stencil_resolve, for drivers without dynamic rendering (RenderPasses)

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkAttachmentDescription2
{
	public VkStructureType sType;
	public void* pNext;
	public uint flags;
	public VkFormat format;
	public uint samples;
	public int loadOp;
	public int storeOp;
	public int stencilLoadOp;
	public int stencilStoreOp;
	public VkImageLayout initialLayout;
	public VkImageLayout finalLayout;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkAttachmentReference2
{
	public const uint Unused = uint.MaxValue;

	public VkStructureType sType;
	public void* pNext;
	public uint attachment;
	public VkImageLayout layout;
	public uint aspectMask;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkSubpassDescription2
{
	public VkStructureType sType;
	public void* pNext;
	public uint flags;
	public int pipelineBindPoint;
	public uint viewMask;
	public uint inputAttachmentCount;
	public VkAttachmentReference2* pInputAttachments;
	public uint colorAttachmentCount;
	public VkAttachmentReference2* pColorAttachments;
	public VkAttachmentReference2* pResolveAttachments;
	public VkAttachmentReference2* pDepthStencilAttachment;
	public uint preserveAttachmentCount;
	public uint* pPreserveAttachments;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkSubpassDescriptionDepthStencilResolve
{
	public VkStructureType sType;
	public void* pNext;
	public uint depthResolveMode;
	public uint stencilResolveMode;
	public VkAttachmentReference2* pDepthStencilResolveAttachment;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkRenderPassCreateInfo2
{
	public VkStructureType sType;
	public void* pNext;
	public uint flags;
	public uint attachmentCount;
	public VkAttachmentDescription2* pAttachments;
	public uint subpassCount;
	public VkSubpassDescription2* pSubpasses;
	public uint dependencyCount;
	public void* pDependencies;
	public uint correlatedViewMaskCount;
	public uint* pCorrelatedViewMasks;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkFramebufferCreateInfo
{
	public VkStructureType sType;
	public void* pNext;
	public uint flags;
	public ulong renderPass;
	public uint attachmentCount;
	public ulong* pAttachments;
	public uint width;
	public uint height;
	public uint layers;
}

[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkRenderPassBeginInfo
{
	public VkStructureType sType;
	public void* pNext;
	public ulong renderPass;
	public ulong framebuffer;
	public VkRect2D renderArea;
	public uint clearValueCount;
	public VkClearValue* pClearValues;
}

/// <summary>Any of the structs that turn on an extension's features: VkBool32s after the header, more than any has.</summary>
[StructLayout( LayoutKind.Sequential )]
internal unsafe struct VkExtensionFeatures
{
	public VkStructureType sType;
	public void* pNext;
	public fixed uint values[24];
}
