using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Editor;

/// <summary>
/// The .NET SDK, Android SDK and JDK that an apk is built with, where Rinten looks for them and installs them.
/// </summary>
internal static class AndroidTools
{
	static string LocalAppData => Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData );
	static string UserProfile => Environment.GetFolderPath( Environment.SpecialFolder.UserProfile );

	/// <summary>
	/// Where the Android SDK is, or null. It isn't taken as one without its platform-tools. Rinten doesn't know about Android Studio's folder, so it has to be told.
	/// </summary>
	public static string FindSdk() => new[]
	{
		Environment.GetEnvironmentVariable( "ANDROID_HOME" ),
		Environment.GetEnvironmentVariable( "ANDROID_SDK_ROOT" ),
		Path.Combine( LocalAppData, "Rinten", "android-sdk" ),
		Path.Combine( UserProfile, "Android", "Sdk" ),
		Path.Combine( LocalAppData, "Android", "Sdk" ),
	}.FirstOrDefault( x => !string.IsNullOrWhiteSpace( x ) && Directory.Exists( Path.Combine( x, "platforms" ) ) && Directory.Exists( Path.Combine( x, "platform-tools" ) ) );

	/// <summary>
	/// The JDKs that .NET 11's android workload builds with.
	/// </summary>
	const int MinJdk = 21, MaxJdk = 25;

	/// <summary>
	/// The newest JDK that can build an apk, or null. One that's been chosen comes before one that's only installed.
	/// </summary>
	public static string FindJdk()
	{
		var programs = Environment.GetFolderPath( Environment.SpecialFolder.ProgramFiles );
		var installed = new[] { Path.Combine( programs, "Microsoft" ), Path.Combine( programs, "Eclipse Adoptium" ), Path.Combine( programs, "Java" ), "/usr/lib/jvm" }
			.Where( Directory.Exists )
			.SelectMany( Directory.GetDirectories )
			.OrderByDescending( JdkVersion );

		return installed
			.Prepend( Path.Combine( LocalAppData, "Rinten", "jdk" ) )
			.Prepend( Environment.GetEnvironmentVariable( "JAVA_HOME" ) )
			.FirstOrDefault( x => JdkVersion( x ) is >= MinJdk and <= MaxJdk );
	}

	/// <summary>
	/// 21, from JAVA_VERSION="21.0.3" in a JDK's release file. 0 if it isn't a JDK.
	/// </summary>
	internal static int JdkVersion( string folder )
	{
		if ( string.IsNullOrWhiteSpace( folder ) ) return 0;

		var release = Path.Combine( folder, "release" );
		if ( !File.Exists( release ) || !File.Exists( Path.Combine( folder, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac" ) ) ) return 0;

		var version = File.ReadLines( release ).FirstOrDefault( x => x.StartsWith( "JAVA_VERSION=" ) )?.Split( '=' )[1].Trim( '"', ' ' );
		return int.TryParse( version?.Split( '.' )[0], out var major ) ? major : 0;
	}

	/// <summary>
	/// Throws if something an apk is built with isn't installed.
	/// </summary>
	public static async Task Require()
	{
		var missing = new List<string>();

		if ( await FindDotnet() is null )
			missing.Add( "the .NET 11 SDK with its android workload" );

		if ( FindSdk() is null )
			missing.Add( "the Android SDK with its platform-tools" );

		if ( FindJdk() is null )
			missing.Add( $"a JDK from {MinJdk} to {MaxJdk}" );

		if ( missing.Count > 0 )
			throw new InvalidOperationException( $"Building an apk needs {string.Join( ", ", missing )}. Rinten can install what's missing: open any project in it, choose Android in Project Settings and press Install" );
	}

	/// <summary>
	/// The dotnet with a .NET 11 SDK and the android workload, or null.
	/// </summary>
	public static async Task<string> FindDotnet()
	{
		var windows = OperatingSystem.IsWindows();
		var user = windows ? Path.Combine( LocalAppData, "Microsoft", "dotnet", "dotnet.exe" ) : Path.Combine( UserProfile, ".dotnet", "dotnet" );

		// Looked up here because Windows tries the folder of the running program before the path, and the runtime s&box ships
		// has a dotnet of its own with no SDK
		var installed = (Environment.GetEnvironmentVariable( "PATH" ) ?? "")
			.Split( Path.PathSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries )
			.Select( x => Path.Combine( x, windows ? "dotnet.exe" : "dotnet" ) );

		foreach ( var dotnet in installed.Prepend( user ).Where( File.Exists ) )
		{
			// The first with a .NET 11 SDK is the one Rinten uses, whether or not it has the workload
			if ( !HasSdk( await Run( dotnet, "--list-sdks" ) ) ) continue;
			return ListsWorkload( await Run( dotnet, "workload list" ), "android" ) ? dotnet : null;
		}

		return null;
	}

	internal static bool HasSdk( string sdks ) => Lines( sdks ).Any( x => x.StartsWith( "11." ) );

	/// <summary>
	/// Whether <c>dotnet workload list</c> has <paramref name="id"/>, in the rows under its dashes.
	/// </summary>
	internal static bool ListsWorkload( string list, string id ) => Lines( list )
		.SkipWhile( x => !x.StartsWith( "---" ) ).Skip( 1 )
		.Any( x => x.Split( ' ', 2 )[0].Equals( id, StringComparison.OrdinalIgnoreCase ) );

	static string[] Lines( string text ) => (text ?? "").Split( '\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries );

	/// <summary>
	/// What a program printed, or null if it failed.
	/// </summary>
	static async Task<string> Run( string executable, string arguments )
	{
		try
		{
			using var process = Process.Start( new ProcessStartInfo( executable, arguments )
			{
				RedirectStandardOutput = true,
				UseShellExecute = false,
				CreateNoWindow = true
			} );

			var output = await process.StandardOutput.ReadToEndAsync();
			await process.WaitForExitAsync();
			return process.ExitCode == 0 ? output : null;
		}
		catch ( System.ComponentModel.Win32Exception )
		{
			return null;
		}
	}
}
