using Borealis.Backend;

namespace Sandbox;

/// <summary>
/// How the renderer is set up for the tiled GPU of a phone or a standalone headset, which a host turns on before
/// <see cref="Graphics.Initialize"/>. Such a GPU loses more than it gains by GPU-driven drawing, a depth prepass and by
/// writing to memory what only its tiles need.
/// </summary>
internal static class MobileRendering
{
	public static bool Enabled { get; set; }

	/// <summary>
	/// <see cref="Borealis.Vulkan.DeviceOptions.SpecializeShader"/>
	/// </summary>
	public static Func<byte[], Borealis.Vulkan.SpecializationConstant[], int, byte[]> SpecializeShader { get; set; }

	/// <summary>
	/// How much of the size a headset asks for its eyes are drawn at, up to <see cref="LargestEyeScale"/>.
	/// </summary>
	public static float EyeScale { get; set; } = 1;

	/// <summary>
	/// Headsets ask for less than their display has: a Quest 3 for 1680 pixels across, of 2064.
	/// </summary>
	public const float LargestEyeScale = 1.3f;

	/// <summary>
	/// Whether to draw the edges of an eye with fewer pixels, where its driver can.
	/// </summary>
	public static bool CoarserEdges { get; set; }

	/// <summary>
	/// What a headset's display is asked to run at, in Hz.
	/// </summary>
	public static float RefreshRate { get; set; } = 72;

	/// <summary>
	/// What a view's width counts as when it picks how detailed a model to draw, of its own: the same model at a distance
	/// whatever <see cref="EyeScale"/> is.
	/// </summary>
	public static float LodScale => Enabled ? 0.6f / Math.Max( EyeScale, 0.1f ) : 1;

	/// <summary>
	/// How many times the pixels that a terrain's mesh may be off by of what the terrain says.
	/// </summary>
	public static float TerrainPixels => Enabled ? 3 : 1;

	/// <summary>
	/// How many times a texture is sampled where a surface is seen at a slant, at most.
	/// </summary>
	public static int Anisotropy { get; set; } = 4;

	/// <summary>
	/// What a camera draws with before its post processing: half the bytes, and no alpha.
	/// </summary>
	public static Borealis.TextureFormat ColorFormat => Enabled ? Borealis.TextureFormat.R11G11B10F : Borealis.TextureFormat.RGBA16161616F;

	/// <summary>
	/// Whether a material that asks for a copy of what's been drawn needs it. The glass made for phones blends instead
	/// (Launcher/BorealisAndroid/Shaders): a tiled GPU has to write its tiles to memory and read them back for a copy.
	/// </summary>
	public static bool CopiesFrame( Material material ) => !Enabled || !string.Equals( System.IO.Path.GetFileNameWithoutExtension( material.ShaderName ), "glass", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Set the device up, once it's made.
	/// </summary>
	public static void Apply( BackendDevice device )
	{
		if ( !Enabled ) return;

		// Common shaders ahead of time are a second or two of a PC, and minutes of a phone. An interface's alone is half a megabyte
		BackendDevice.QueuesLoadPipelines = false;

		// But a game's effects can need the depth chain at any moment, and making it then stops the picture for up to 0.1 s
		BackendDevice.QueuesDepthChains = true;

		// Not the whole shader for every material first: it takes the driver longer, and nothing draws it for long
		device.Surfaces.SpecializeInBackground = false;
		device.Surfaces.SpecializeFeatures = true;
		device.DiscardsDepth = true;
		device.KeepsScopes = true;
		PainterBatcher.SeparatesSimple = true;
		device.GpuDriven = false;

		// These GPUs read a uniform buffer much faster than a storage buffer
		device.MaterialUniforms = true;

		// The simpler meshes made when the game was packed (Launcher/SandboxAndroid/Packer)
		device.DrawsCookedLevels = true;
		device.LodPixels = 1.5f;
		Borealis.Culling.SizeCull.CascadeTexels = 4;
		device.Gpu.SetAnisotropyLimit( Anisotropy );
		Borealis.Features.LightBinnerFeature.CullLightsOnCpu = true;
		Borealis.FrameRecorder.WholePasses = true;
		Borealis.Features.MeshRenderFeature.CutoutsDepthFirst = true;
		Borealis.Shadows.ShadowReceiverMasks.Enabled = false;
		Borealis.Shadows.ShadowMapper.FarCascadeCache = false;

		// Small bumps in the ground take a vertex for each texel near the camera
		Terrain.UseVertexDisplacement = false;

		// The shaders made for phones don't read the first two (Launcher/BorealisAndroid/Shaders). The rest go over the whole
		// frame a few times, which is most of what such a GPU can do in a frame
		Rendering.ScreenSpaceReflectionsPass.DownsampleRatio = 0;
		AmbientOcclusion.UserQuality = 0;
		Bloom.UserEnabled = false;
		DepthOfField.Quality = 0;
		MotionBlur.Quality = 0;
		MotionBlur.UserScale = 0;

		Rendering.ShadowMapper.MaxCascades = 2;
		Rendering.ShadowMapper.MaxCascadeResolution = 1024;
		Rendering.ShadowMapper.CascadeDistance = 2500;

		// One sample of the shadow for each pixel, rather than 16
		Rendering.ShadowMapper.ShadowFilter = 0;
	}
}
