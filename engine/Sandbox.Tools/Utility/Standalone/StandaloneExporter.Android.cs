using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Editor;

partial class StandaloneExporter
{
	/// <summary>
	/// Steps of an Android export and how far through it they are, by how their line in Rinten's log starts.
	/// </summary>
	private static readonly (string Message, float Fraction)[] AndroidSteps =
	[
		("Compiling assemblies", 0.45f),
		("Compiling pictures", 0.5f),
		("Compiling the engine", 0.55f),
		("Building manifest", 0.6f),
		("Copying files", 0.65f),
		("Baking shaders", 0.75f),
		("Packaged ", 0.98f),
	];

	/// <summary>
	/// How the lines in Rinten's log start that say something of the game didn't make it across.
	/// </summary>
	private static readonly string[] AndroidIssues = ["skipped ", "shader waiting on the renderer", "still in their units", "port failed", "-export: "];

	private const int MaxAndroidIssues = 50;

	private readonly List<string> _androidIssues = new();
	private float _androidProgress;

	/// <summary>
	/// Makes an apk with Rinten: port a copy of the project into a new one in the temp folder, then have Rinten build that.
	/// The project itself isn't written to.
	/// </summary>
	private async Task RunAndroid()
	{
		var rinten = RintenInstall.Open( _exportConfig.RintenPath );
		await AndroidTools.Require();

		// Not what ships, Rinten compiles the ported code. Errors in the game's own code are clearer from here.
		AndroidProgress( "Compiling the game", 0.02f );
		await Compile();

		foreach ( var package in _exportConfig.CodePackages )
			AddAndroidIssue( $"The code uses the cloud asset {package}, which Rinten can't download" );

		// Rinten names a ported project after its folder, and the apk's package id after that: com.rinten.<ident>
		var workspace = Path.Combine( Path.GetTempPath(), $"sbox-android-{Guid.NewGuid():N}" );
		var ported = Path.Combine( workspace, Project.Package.Ident );
		Directory.CreateDirectory( ported );

		var source = Path.Combine( workspace, "source" );
		await Task.Run( () => RintenCode.CopyProject( Project.GetRootPath(), source ) );

		// Rinten writes the apk beside the folder it's told to export to, and deletes that folder after. So only the
		// finished apk goes in the target folder, which can have anything in it.
		var content = Path.Combine( workspace, "export", "content" );
		var apk = Path.Combine( workspace, "export", $"{_exportConfig.ExecutableName}.apk" );
		var target = Path.Combine( Path.GetFullPath( _exportConfig.TargetDir ), Path.GetFileName( apk ) );
		Directory.CreateDirectory( Path.GetDirectoryName( apk ) );

		Logger.Info( $"Porting to {ported}.." );
		AndroidProgress( "Porting the project to Rinten", 0.05f );
		await RunRinten( rinten, $"-project \"{Path.Combine( source, Path.GetFileName( Project.ConfigFilePath ) )}\" -port \"{ported}\"" );

		// It exits with 0 whether or not it ported anything
		var projectFile = Directory.EnumerateFiles( ported, "*.rinproj" ).FirstOrDefault()
			?? throw new InvalidOperationException( $"Rinten couldn't port the project, see {rinten.LogFile}" );

		WriteAndroidSettings( projectFile, _exportConfig );

		// Renaming is all that can be done to code: nothing says which of its numbers are distances
		var codeFiles = await Task.Run( () => RintenCode.Port( source, ported ) );
		foreach ( var file in Directory.EnumerateFiles( ported, "*.rinproj", SearchOption.AllDirectories ) )
			DefineRinten( file );

		if ( codeFiles > 0 )
			AddAndroidIssue( $"{codeFiles} code files only had their namespaces changed. Rinten measures in metres with Y up, not inches with Z up, so distances, speeds and directions in code need their own values in #if RINTEN" );

		Logger.Info( $"Building {target}.." );
		AndroidProgress( "Opening the ported project in Rinten", 0.4f );
		var exitCode = await RunRinten( rinten, $"-project \"{projectFile}\" -export android -exportto \"{content}\"" );

		if ( File.Exists( apk ) )
		{
			AddAndroidIssue( "Rinten packaged the game itself, which includes the game's source code" );
		}
		else
		{
			// Exit code 2 is an export with problems, but it's there. Any other and it stopped partway.
			if ( exitCode != 2 || !File.Exists( Path.Combine( content, Standalone.GamePath, "standalone.manifest.json" ) ) )
				throw new InvalidOperationException( $"Rinten didn't build the game (exit code {exitCode}), see {rinten.LogFile}. The ported project is in {ported}" );

			_androidIssues.RemoveAll( x => x.StartsWith( "-export: no apk" ) );
			AndroidProgress( "Building the apk", 0.9f );
			await PackageAndroid( rinten, projectFile, content, workspace, apk );
		}

		ValidateApk( apk );
		Directory.CreateDirectory( Path.GetDirectoryName( target ) );
		File.Copy( apk, target, true );

		try { Directory.Delete( workspace, true ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { Logger.Warning( e, $"Couldn't remove {workspace}" ); }

		AndroidProgress( $"Wrote {target}", 1.0f );
	}

	/// <summary>
	/// Build the apk from the game Rinten exported to <paramref name="content"/>. Rinten 0.6 fails at this on Windows: it
	/// quotes a folder that ends in a backslash, which escapes the quote and runs the rest of its arguments together.
	/// </summary>
	private async Task PackageAndroid( RintenInstall rinten, string projectFile, string content, string workspace, string apk )
	{
		// The game's source and docs, as our own exports leave out. The compiled assemblies are what runs.
		var assemblies = Path.Combine( content, Standalone.GamePath, ".bin" );
		foreach ( var file in Directory.EnumerateFiles( assemblies ).Where( x => !x.EndsWith( ".dll", StringComparison.OrdinalIgnoreCase ) ).ToArray() )
			File.Delete( file );

		var payload = Path.Combine( workspace, "payload.zip" );
		await Task.Run( () => ZipFile.CreateFromDirectory( content, payload ) );

		var output = Path.Combine( workspace, "package" );
		var start = new ProcessStartInfo( await AndroidTools.FindDotnet() )
		{
			WorkingDirectory = workspace,
			RedirectStandardOutput = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};

		foreach ( var argument in new[] { "build", rinten.AndroidProject, "-c", "Release", "-f", "net11.0-android", "-nologo", "-o", output } )
			start.ArgumentList.Add( argument );

		foreach ( var (name, value) in GetPackageProperties( rinten, projectFile, payload ) )
			start.ArgumentList.Add( $"-p:{name}={value}" );

		using var process = Process.Start( start );
		var log = await process.StandardOutput.ReadToEndAsync();
		await process.WaitForExitAsync();

		// Signed with the debug key, which is all a phone needs to install it but not what a store takes
		var signed = process.ExitCode == 0 ? Directory.EnumerateFiles( output, "*-Signed.apk", SearchOption.AllDirectories ).FirstOrDefault() : null;
		if ( signed is null )
		{
			Logger.Warning( log );
			throw new InvalidOperationException( $"The apk didn't build (exit code {process.ExitCode}), see the console. The exported game is in {content}" );
		}

		File.Copy( signed, apk, true );
	}

	/// <summary>
	/// What Rinten's Android project is built with.
	/// </summary>
	private Dictionary<string, string> GetPackageProperties( RintenInstall rinten, string projectFile, string payload )
	{
		if ( !Project.Config.TryGetMeta( "ControlModes", out ControlModeSettings controlModes ) )
			controlModes = new();

		var ident = (string)JsonNode.Parse( File.ReadAllText( projectFile ) )["Ident"];

		return new()
		{
			["RintenPayloadZip"] = payload,
			["RintenBin"] = rinten.AndroidBinaries.Replace( '\\', '/' ) + "/",
			["ApplicationId"] = $"com.rinten.{PackageName( ident )}",
			["RintenLabel"] = PackageLabel( Project.Config.Title ?? ident ),
			["RintenOrientation"] = _exportConfig.AndroidOrientation switch
			{
				AndroidOrientation.Portrait => "sensorPortrait",
				AndroidOrientation.Auto => "fullUser",
				_ => "sensorLandscape"
			},
			["RintenVr"] = controlModes.IsVROnly ? "true" : "false",
			["RintenMicrophone"] = _exportConfig.AndroidMicrophone ? "true" : "false",
			["AndroidSdkDirectory"] = AndroidTools.FindSdk(),
			["JavaSdkDirectory"] = AndroidTools.FindJdk(),
		};
	}

	/// <summary>
	/// One part of a package id: lower case letters, digits and underscores, not starting with a digit.
	/// </summary>
	internal static string PackageName( string ident )
	{
		var name = string.Concat( ident.ToLowerInvariant().Select( x => char.IsAsciiLetterOrDigit( x ) ? x : '_' ) );
		return char.IsAsciiLetter( name[0] ) ? name : $"g{name}";
	}

	/// <summary>
	/// The name under the icon, without what MSBuild or its list of manifest placeholders would read as something else.
	/// </summary>
	internal static string PackageLabel( string title ) => string.Concat( title.Select( x => ";=,%$@\"".Contains( x ) ? ' ' : x ) ).Trim();

	/// <summary>
	/// Run Rinten's editor to the end, passing on its log.
	/// </summary>
	private async Task<int> RunRinten( RintenInstall rinten, string arguments )
	{
		var start = new ProcessStartInfo( rinten.Executable, arguments )
		{
			WorkingDirectory = Path.GetDirectoryName( rinten.Executable ),
			UseShellExecute = false
		};

		// Our native folder is first in our own path, and has other builds of libraries that Rinten loads
		var engineDir = Path.GetFullPath( Environment.CurrentDirectory );
		start.Environment["PATH"] = string.Join( Path.PathSeparator, (Environment.GetEnvironmentVariable( "PATH" ) ?? "")
			.Split( Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries )
			.Where( x => !x.Replace( '/', Path.DirectorySeparatorChar ).StartsWith( engineDir, StringComparison.OrdinalIgnoreCase ) ) );

		if ( AndroidTools.FindSdk() is { } sdk )
			start.Environment["ANDROID_HOME"] = sdk;

		var log = new RintenLog( rinten.LogFile, DateTime.Now );
		using var process = Process.Start( start );

		while ( !process.HasExited )
		{
			await Task.Delay( 250 );
			log.Read().ForEach( ReadRintenMessage );
		}

		log.Read().ForEach( ReadRintenMessage );
		return process.ExitCode;
	}

	private void ReadRintenMessage( string message )
	{
		Logger.Info( $"[Rinten] {message}" );
		message = message.Trim();

		// "port: 30% - Porting Assets/models/thing.vmdl"
		if ( message.StartsWith( "port: " ) && message.IndexOf( "% - " ) is var percent and > 0 && int.TryParse( message.AsSpan( 6, percent - 6 ), out var ported ) )
			AndroidProgress( message[(percent + 4)..], 0.05f + ported / 100f * 0.35f );
		else if ( AndroidIssues.Any( message.StartsWith ) )
			AddAndroidIssue( message );
		else if ( AndroidSteps.FirstOrDefault( x => message.StartsWith( x.Message ) ) is { Message: not null } step )
			AndroidProgress( message.TrimEnd( '.' ), step.Fraction );
	}

	private void AddAndroidIssue( string issue )
	{
		Logger.Warning( issue );

		if ( _androidIssues.Count == MaxAndroidIssues ) _androidIssues.Add( "There are more, see the console" );
		if ( _androidIssues.Count < MaxAndroidIssues ) _androidIssues.Add( issue );
	}

	private void AndroidProgress( string operation, float fraction )
	{
		if ( OnProgressChanged is null ) return;

		// A step's line can come up again, like the engine compiling its own projects
		_androidProgress = Math.Max( _androidProgress, fraction );

		UpdateProgress( new ExportProgress
		{
			ProgressFraction = _androidProgress,
			CurrentOperation = operation,
			BuildIssues = _androidIssues.ToArray()
		} );
	}

	/// <summary>
	/// Rinten takes the apk's settings from the project's metadata, where its own export page keeps them.
	/// </summary>
	internal static void WriteAndroidSettings( string projectFile, ExportConfig config )
	{
		var project = JsonNode.Parse( File.ReadAllText( projectFile ) ).AsObject();
		var metadata = GetObject( project, "Metadata" );

		metadata["Build.ExecutableName"] = config.ExecutableName;
		metadata["Build.Orientation"] = config.AndroidOrientation.ToString().ToLowerInvariant();
		metadata["Build.Microphone"] = config.AndroidMicrophone;

		File.WriteAllText( projectFile, project.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
	}

	/// <summary>
	/// Compile a ported project, the game or a library of it, with RINTEN defined. Code can tell the engines apart with that.
	/// </summary>
	internal static void DefineRinten( string projectFile )
	{
		var project = JsonNode.Parse( File.ReadAllText( projectFile ) ).AsObject();
		var compiler = GetObject( GetObject( project, "Metadata" ), "Compiler" );

		var defines = ((string)compiler["DefineConstants"] ?? "SANDBOX").Split( ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		compiler["DefineConstants"] = string.Join( ';', defines.Append( "RINTEN" ).Distinct() );

		File.WriteAllText( projectFile, project.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
	}

	private static JsonObject GetObject( JsonObject parent, string name )
	{
		if ( parent[name] is not JsonObject value )
			parent[name] = value = new JsonObject();

		return value;
	}

	/// <summary>
	/// Fails the export if the apk couldn't start: without its native engine it installs, then closes on its first frame.
	/// </summary>
	internal static void ValidateApk( string path )
	{
		using var apk = ZipFile.OpenRead( path );

		foreach ( var entry in new[] { "AndroidManifest.xml", "lib/arm64-v8a/librintencore.so" } )
		{
			if ( apk.GetEntry( entry ) is null )
				throw new InvalidDataException( $"{path} has no {entry}, so the game wouldn't start" );
		}
	}
}
