global using static Sandbox.MathX;

// The little that s&box's OpenXR code (Sandbox.Engine/Platform/VR/OpenXR) uses of the rest of the engine
namespace Facepunch.XR
{
	/// <summary>
	/// Its log, which goes to the app's.
	/// </summary>
	internal sealed class Logger( string name )
	{
		public static Action<string> Write { get; set; } = _ => { };

		public void Trace( string message ) => Write( $"{name}: {message}" );
		public void Info( string message ) => Write( $"{name}: {message}" );
		public void Warning( string message ) => Write( $"[Warning] {name}: {message}" );
		public void Error( string message ) => Write( $"[Error] {name}: {message}" );
	}

	/// <summary>
	/// The controller bindings, from the content the app unpacked.
	/// </summary>
	internal static class EngineFileSystem
	{
		public static class CoreContent
		{
			public static string ReadAllText( string path ) => File.ReadAllText( Path.Combine( (string)AppContext.GetData( "APP_CONTEXT_BASE_DIRECTORY" ), "core", path ) );
		}
	}
}

namespace Sandbox.VR
{
	internal enum MotionRange
	{
		Hand,
		Controller
	}
}
