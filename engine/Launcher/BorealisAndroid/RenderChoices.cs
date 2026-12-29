using Borealis;
using Borealis.Backend;
using Borealis.Shadows;

namespace BorealisAndroid;

/// <summary>
/// The parts of the renderer worth changing for a GPU like a headset's. The defaults are how it runs on a PC, and
/// <see cref="ForMobile"/> what a Quest 2 draws with in half the time.
/// </summary>
internal sealed record RenderChoices
{
	public bool GpuDriven { get; init; } = true;
	public bool Visibility { get; init; } = true;
	public bool Compaction { get; init; } = true;
	public bool Culling { get; init; } = true;
	public bool HiZ { get; init; } = true;
	public bool Prepass { get; init; } = true;

	/// <summary>
	/// Leave out of the sun's shadow maps what no pixel on screen could be shaded by, which takes a pass over the depth.
	/// </summary>
	public bool ShadowReceivers { get; init; } = true;

	public bool Shadows { get; init; } = true;
	public int ShadowSize { get; init; } = 2048;
	public int Cascades { get; init; } = 3;

	/// <summary>
	/// How far from the camera the sun casts shadows. The maps are spread over it, and what is small next to their texels casts
	/// none.
	/// </summary>
	public float ShadowDistance { get; init; } = 15000;

	/// <summary>
	/// Keep the last cascade's still casters in a map of their own, copied over each frame. In the test scenes that cascade
	/// comes out empty with it, on a PC too.
	/// </summary>
	public bool FarShadowCache { get; init; } = true;

	/// <summary>
	/// Four bytes a pixel instead of eight, with no alpha.
	/// </summary>
	public bool SmallColor { get; init; }

	/// <summary>
	/// The most pixels across the picture is drawn with before it's stretched to the screen. Phones and headsets have more
	/// than they can light.
	/// </summary>
	public int MaxWidth { get; init; } = 1280;

	/// <summary>
	/// Four bytes a pixel of depth and stencil instead of five or eight.
	/// </summary>
	public bool SmallDepth { get; init; }

	/// <summary>
	/// Leave depth in the tiles it was drawn in instead of writing it to memory. Only works without the prepass.
	/// </summary>
	public bool DiscardDepth { get; init; }

	/// <summary>
	/// How many times a texture is sampled where a surface is seen at a slant, at most. It's what a floor costs most of.
	/// </summary>
	public int Anisotropy { get; init; } = 16;

	/// <summary>
	/// Make a shader for each kind of material, without what that kind doesn't use.
	/// </summary>
	public bool ShaderPerMaterial { get; init; } = true;

	/// <summary>
	/// Samples a pixel, to smooth edges.
	/// </summary>
	public int Samples { get; init; } = 1;

	/// <summary>
	/// Coloured point lights to add to the physics scene, to measure.
	/// </summary>
	public int Lights { get; init; }

	/// <summary>
	/// <see cref="ShaderSpecializer.LeaveOut"/>, which takes a device of its own.
	/// </summary>
	public uint LeaveOut { get; init; }

	/// <summary>
	/// What a renderer is set to, to start from.
	/// </summary>
	public static RenderChoices Of( BackendDevice backend, RenderSystem system, ShadowSettings shadows ) => new()
	{
		GpuDriven = backend.GpuDriven,
		Visibility = backend.GpuDrivenVisibility,
		Compaction = backend.GpuDrivenCompaction,
		Culling = backend.GpuDrivenCulling,
		HiZ = backend.HiZOcclusion,
		Prepass = system.DepthPrepass,
		ShadowReceivers = ShadowReceiverMasks.Enabled,
		Shadows = system.Shadows,
		ShadowSize = shadows.MaxCascadeResolution,
		Cascades = shadows.MaxCascades,
		ShadowDistance = shadows.CascadeDistance,
		FarShadowCache = ShadowMapper.FarCascadeCache,
	};

	/// <summary>
	/// Without what costs a tiled GPU more than it saves: a Quest 2 took 61 ms a frame with GPU-driven drawing and shadow
	/// receivers and 40 without. The smaller formats and shadows were faster on it too, and the prepass no use. And without
	/// <see cref="FarShadowCache"/>, for the shadows it loses.
	/// </summary>
	public RenderChoices ForMobile() => this with
	{
		GpuDriven = false,
		ShadowReceivers = false,
		FarShadowCache = false,
		Prepass = false,
		DiscardDepth = true,
		SmallColor = true,
		SmallDepth = true,
		ShadowSize = 1024,
		Cascades = 2,
		ShadowDistance = 2500,
		Anisotropy = 4,
	};

	/// <summary>
	/// Whether a device and scene made for one can draw the other: neither its shaders' parts nor its lights change.
	/// </summary>
	public bool SharesDevice( RenderChoices other ) => LeaveOut == other.LeaveOut && Lights == other.Lights;

	public void Apply( BackendDevice backend, RenderSystem system, ShadowSettings shadows )
	{
		// Not the whole shader for every material first: it takes the driver longer, and nothing draws it for long
		backend.Surfaces.SpecializeInBackground = false;
		backend.Surfaces.SpecializeFeatures = ShaderPerMaterial;
		backend.Gpu.SetAnisotropyLimit( Anisotropy );
		backend.DiscardsDepth = DiscardDepth;
		backend.GpuDriven = GpuDriven;
		backend.GpuDrivenVisibility = Visibility;
		backend.GpuDrivenCompaction = Compaction;
		backend.GpuDrivenCulling = Culling;
		backend.HiZOcclusion = HiZ;
		system.DepthPrepass = Prepass;
		ShadowReceiverMasks.Enabled = ShadowReceivers;
		system.Shadows = Shadows;
		shadows.MaxCascadeResolution = ShadowSize;
		shadows.MaxCascades = Cascades;
		shadows.CascadeDistance = ShadowDistance;
		ShadowMapper.FarCascadeCache = FarShadowCache;
	}

	public void Apply( PhysicsScene scene )
	{
		Apply( scene.Backend, scene.Renderer, scene.Shadows );
		scene.SetLights( Lights );
		scene.Samples = Samples;
		scene.DepthFormat = SmallDepth ? TextureFormat.D24S8 : TextureFormat.D32FS8;
		scene.ColorFormat = SmallColor ? TextureFormat.R11G11B10F : TextureFormat.RGBA16161616F;
	}

	/// <summary>
	/// The size to draw at for a screen of this size.
	/// </summary>
	public (int Width, int Height) SizeFor( int width, int height )
	{
		var scale = Math.Min( 1, MaxWidth / (float)Math.Max( width, height ) );
		return ((int)(width * scale), (int)(height * scale));
	}
}
