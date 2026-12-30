using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;

namespace Editor;

partial class StandaloneExporter
{
	private const int MaxAndroidIssues = 50;

	private readonly List<string> _androidIssues = new();

	/// <summary>
	/// Makes an apk that runs the game on s&amp;box's engine in a headset: engine/Launcher/SandboxAndroid with this game's code
	/// and content in it. The project itself isn't written to.
	/// </summary>
	private async Task RunAndroid()
	{
		var game = Path.GetFullPath( Environment.CurrentDirectory );
		var launcher = Path.GetFullPath( Path.Combine( game, "..", "engine", "Launcher" ) );
		if ( !File.Exists( Path.Combine( launcher, "SandboxAndroid", "SandboxAndroid.csproj" ) ) )
			throw new InvalidOperationException( $"An apk is built with s&box's source code, which isn't in {Path.GetDirectoryName( launcher )}. Export from an editor built from the sbox-public repository" );

		await AndroidTools.Require();

		AndroidProgress( "Compiling the game", 0.02f );
		await Compile();

		foreach ( var package in _exportConfig.CodePackages )
			await AddCodePackageReference( package );

		PackageManifest.Errors.ForEach( AddAndroidIssue );

		// Kept for the next export, which then only does what changed. Android's tools don't take long paths, so not in the project
		var id = AndroidPackageId( Project.Config.Org, Project.Config.Ident );
		var workspace = Path.Combine( Path.GetTempPath(), "sbox-android", id );
		Directory.CreateDirectory( workspace );

		await BuildEngineShaders( game, launcher );

		AndroidProgress( "Compiling the game's shaders for headsets", 0.2f );
		var shaders = await BuildGameShaders( game, Path.Combine( workspace, "shaders" ) );

		AndroidProgress( "Gathering content", 0.3f );
		var packed = Path.Combine( workspace, "packed" );
		await PackAndroid( game, launcher, workspace, packed, shaders );

		AndroidProgress( "Building the apk", 0.6f );
		var apk = await BuildApk( launcher, workspace, packed, id );
		ValidateApk( apk, packed );

		var target = Path.Combine( Path.GetFullPath( _exportConfig.TargetDir ), $"{_exportConfig.ExecutableName}.apk" );
		Directory.CreateDirectory( Path.GetDirectoryName( target ) );
		await Task.Run( () => File.Copy( apk, target, true ) );

		AndroidProgress( $"Wrote {target}", 1.0f );
	}

	/// <summary>
	/// The engine's shaders are lighter in a headset, and compiled the first time a game is exported or when they change.
	/// </summary>
	private async Task BuildEngineShaders( string game, string launcher )
	{
		var folder = Path.Combine( launcher, "BorealisAndroid", "Shaders" );
		var built = new FileInfo( Path.Combine( game, ".source2", "mobile", "built.txt" ) );
		var sources = Directory.EnumerateFiles( Path.Combine( game, "core", "shaders" ), "*", SearchOption.AllDirectories )
			.Where( GameSlangShaders.IsSource )
			.Concat( Directory.EnumerateFiles( folder ) );

		if ( built.Exists && sources.All( x => File.GetLastWriteTimeUtc( x ) <= built.LastWriteTimeUtc ) ) return;

		AndroidProgress( "Compiling the engine's shaders for headsets, which takes some minutes the first time", 0.05f );
		await RunAndroidTool( "The engine's shaders didn't compile", "powershell", folder, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine( folder, "build.ps1" )] );
	}

	/// <summary>
	/// Compile the shaders among the game's files against the headset's version of the engine's. Returns the folder they're in,
	/// by the same paths.
	/// </summary>
	private async Task<string> BuildGameShaders( string game, string folder )
	{
		var sources = PackageManifest.Assets.Where( x => x.AbsolutePath is not null && GameSlangShaders.IsSource( x.AbsolutePath ) ).ToArray();
		var kept = sources.Select( x => Path.GetFullPath( Path.Combine( folder, x.Name ) ) ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		Directory.CreateDirectory( folder );

		foreach ( var old in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ).Where( x => GameSlangShaders.IsSource( x ) && !kept.Contains( x ) ).ToArray() )
		{
			File.Delete( old );
			File.Delete( $"{old}_c" );
		}

		if ( sources.Length == 0 ) return folder;

		foreach ( var source in sources )
		{
			var target = Path.Combine( folder, source.Name );
			Directory.CreateDirectory( Path.GetDirectoryName( target ) );
			File.Copy( source.AbsolutePath, target, true );
		}

		var mobile = Path.Combine( game, ".source2", "mobile", "game" );
		await RunAndroidTool( "The game's shaders didn't compile for headsets", Path.Combine( mobile, "bin", "managed", "ShaderCompiler.exe" ), mobile, ["-slang", "-assets", folder] );
		return folder;
	}

	/// <summary>
	/// Put the game, and what it uses of the engine's content, in <paramref name="packed"/> as the app expects it.
	/// </summary>
	private async Task PackAndroid( string game, string launcher, string workspace, string packed, string shaders )
	{
		var code = Path.Combine( workspace, "code" );
		var made = Path.Combine( workspace, "made" );
		foreach ( var folder in new[] { code, made } )
		{
			if ( Directory.Exists( folder ) ) Directory.Delete( folder, true );
			Directory.CreateDirectory( folder );
		}

		foreach ( var (name, contents) in _exportConfig.AssemblyFiles )
			File.WriteAllBytes( Path.Combine( code, Path.GetFileName( name ) ), (byte[])contents );

		var mobileShaders = Path.Combine( game, ".source2", "mobile", "game", "core" );
		var list = new StringBuilder();
		foreach ( var file in PackageManifest.Assets )
		{
			var path = file.AbsolutePath;
			if ( path is null )
			{
				if ( file.Contents is null ) continue;
				path = Path.Combine( made, file.Name );
				Directory.CreateDirectory( Path.GetDirectoryName( path ) );
				File.WriteAllBytes( path, file.Contents );
			}

			if ( GameSlangShaders.IsSource( path ) ) continue;
			if ( path.EndsWith( ".shader_c", StringComparison.OrdinalIgnoreCase ) )
			{
				// A headset can't draw with the one that's made for PCs
				if ( File.Exists( Path.Combine( mobileShaders, file.Name ) ) ) continue;
				if ( File.Exists( Path.Combine( shaders, file.Name ) ) ) path = Path.Combine( shaders, file.Name );
				else AddAndroidIssue( $"{file.Name} came without its source, so it couldn't be compiled for headsets. What uses it might not draw" );
			}

			list.Append( file.Name ).Append( '\t' ).Append( path ).Append( '\n' );
		}

		var (splash, picture) = DrawAndroidSplash( workspace );
		if ( picture is not null ) list.Append( "ui/loading_screen.png\t" ).Append( picture ).Append( '\n' );

		var files = Path.Combine( workspace, "files.txt" );
		File.WriteAllText( files, list.ToString() );

		var dotnet = await AndroidTools.FindDotnet();
		var project = Path.Combine( launcher, "SandboxAndroid" );
		await RunAndroidTool( "The content packer didn't build", dotnet, project, ["build", Path.Combine( project, "Packer", "Packer.csproj" ), "-c", "Release", "-nologo", "-v", "q"] );

		var arguments = new List<string> { Path.Combine( project, "Packer", "bin", "Release", "net11.0", "AndroidPacker.dll" ), game, packed, "-project", Project.ConfigFilePath, "-code", code };

		// The project's own too, for what only its code names and publishing leaves out
		foreach ( var content in new[] { "content", "citizen", "flatgrass" }.Select( x => Path.Combine( game, "addons", x, "Assets" ) ).Append( Project.GetAssetsPath() ).Where( Directory.Exists ) )
			arguments.AddRange( ["-content", content] );

		// The shaders for headsets go in the place of any other
		arguments.AddRange( ["-files", files, "-replace", mobileShaders, "-keep", Path.Combine( project, "Content.txt" ), "-splash", splash] );

		if ( !string.IsNullOrEmpty( _exportConfig.TargetIcon ) )
		{
			var icon = Path.Combine( workspace, "icon.png" );
			using var bitmap = File.Exists( _exportConfig.TargetIcon ) ? Bitmap.CreateFromBytes( File.ReadAllBytes( _exportConfig.TargetIcon ) ) : null;
			if ( bitmap.IsValid() )
			{
				File.WriteAllBytes( icon, bitmap.ToPng() );
				arguments.AddRange( ["-icon", icon] );
			}
			else
			{
				AddAndroidIssue( $"Couldn't read the icon {_exportConfig.TargetIcon}, so the app has s&box's" );
			}
		}

		await RunAndroidTool( "The content couldn't be packed", dotnet, workspace, arguments );
	}

	/// <summary>
	/// What the headset shows from when the app is opened until it can draw its loading screen: the startup image, or the game's
	/// name. Returns the files of it, and of the startup image if there is one.
	/// </summary>
	private (string Splash, string Picture) DrawAndroidSplash( string workspace )
	{
		if ( Project.Config.GetMetaOrDefault( "LoadingScene", "" ) is { Length: > 0 } loading && loading == Project.Config.GetMetaOrDefault( "StartupScene", "" ) )
			AddAndroidIssue( $"The Loading Scene is the scene the game starts with, {loading}, so the game's name is shown while it loads. Choose a small one for it" );

		var splash = Path.Combine( workspace, "splash.png" );
		if ( !string.IsNullOrEmpty( _exportConfig.StartupImage ) )
		{
			using var image = LoadStartupImage( _exportConfig.StartupImage );
			var size = Math.Min( 1, 1280f / Math.Max( image.Width, image.Height ) );
			using var small = image.Resize( Math.Max( 1, (int)(image.Width * size) ), Math.Max( 1, (int)(image.Height * size) ) );
			File.WriteAllBytes( splash, small.ToPng() );
			return (splash, splash);
		}

		var title = string.IsNullOrWhiteSpace( Project.Config.Title ) ? Project.Config.Ident : Project.Config.Title;
		using var bitmap = new Bitmap( 1024, 512 );
		bitmap.Clear( Color.Transparent );
		bitmap.DrawText( new TextRendering.Scope( title, Color.White, 84, "Inter", 700 ), new Rect( 32, 32, 960, 288 ), TextFlag.CenterBottom | TextFlag.WordWrap );
		bitmap.DrawText( new TextRendering.Scope( "Loading", new Color( 0.6f, 0.64f, 0.72f ), 42, "Inter", 400 ), new Rect( 32, 344, 960, 80 ), TextFlag.CenterTop );
		File.WriteAllBytes( splash, bitmap.ToPng() );
		return (splash, null);
	}

	/// <summary>
	/// Build the app around what's in <paramref name="packed"/>. Returns the apk's path.
	/// </summary>
	private async Task<string> BuildApk( string launcher, string workspace, string packed, string id )
	{
		static string Folder( string path ) => path.Replace( '\\', '/' ) + "/";

		var output = Path.Combine( workspace, "apk" );
		if ( Directory.Exists( output ) ) Directory.Delete( output, true );

		await RunAndroidTool( "The apk didn't build", await AndroidTools.FindDotnet(), workspace,
		[
			"build", Path.Combine( launcher, "SandboxAndroid", "SandboxAndroid.csproj" ), "-c", "Release", "-nologo", "-v", "q",
			$"-p:Packed={Folder( packed )}",
			$"-p:IntermediateOutputPath={Folder( Path.Combine( workspace, "obj" ) )}",
			$"-p:OutputPath={Folder( output )}",
			$"-p:ApplicationId={id}",
			$"-p:ApplicationVersion={AndroidVersion( _exportConfig.BuildDate )}",
			$"-p:AndroidSdkDirectory={AndroidTools.FindSdk()}",
			$"-p:JavaSdkDirectory={AndroidTools.FindJdk()}",
		] );

		// Signed with this PC's debug key, which a headset takes and a store doesn't
		return Directory.EnumerateFiles( output, "*-Signed.apk", SearchOption.AllDirectories ).FirstOrDefault()
			?? throw new InvalidOperationException( $"The build made no apk in {output}" );
	}

	/// <summary>
	/// The app's id, which has to stay the same for an apk to update the one that's installed.
	/// </summary>
	internal static string AndroidPackageId( string org, string ident ) => $"com.sbox.{PackageName( org ?? "local" )}.{PackageName( ident )}";

	/// <summary>
	/// One part of a package id: lower case letters, digits and underscores, not starting with a digit.
	/// </summary>
	internal static string PackageName( string ident )
	{
		var name = string.Concat( ident.ToLowerInvariant().Select( x => char.IsAsciiLetterOrDigit( x ) ? x : '_' ) );
		return name.Length > 0 && char.IsAsciiLetter( name[0] ) ? name : $"g{name}";
	}

	/// <summary>
	/// Android only installs a version over one that isn't newer, so it's the minutes until it was built.
	/// </summary>
	internal static int AndroidVersion( DateTime built ) => Math.Max( 1, (int)(built.ToUniversalTime() - new DateTime( 2025, 1, 1, 0, 0, 0, DateTimeKind.Utc )).TotalMinutes );

	/// <summary>
	/// Run a program to its end with its output in the log, and throw with the errors in it if it failed.
	/// </summary>
	private static async Task RunAndroidTool( string problem, string executable, string folder, IEnumerable<string> arguments )
	{
		var start = new ProcessStartInfo( executable )
		{
			WorkingDirectory = folder,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};

		foreach ( var argument in arguments ) start.ArgumentList.Add( argument );

		// The editor runs on a .NET of its own, which has no SDK
		foreach ( var name in start.Environment.Keys.Where( x => x.StartsWith( "DOTNET_ROOT", StringComparison.OrdinalIgnoreCase ) || x.StartsWith( "MSBUILD", StringComparison.OrdinalIgnoreCase ) || x == "DOTNET_HOST_PATH" ).ToArray() )
			start.Environment.Remove( name );

		// Build servers that outlive the build would keep its output open
		start.Environment["MSBUILDDISABLENODEREUSE"] = "1";

		var lines = new List<string>();
		void Read( object _, DataReceivedEventArgs e )
		{
			if ( string.IsNullOrWhiteSpace( e.Data ) ) return;
			lock ( lines ) lines.Add( e.Data );
		}

		using var process = new Process { StartInfo = start };
		process.OutputDataReceived += Read;
		process.ErrorDataReceived += Read;
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		await process.WaitForExitAsync();

		foreach ( var line in lines ) Logger.Info( line );
		if ( process.ExitCode == 0 ) return;

		var errors = lines.Where( x => x.Contains( "error", StringComparison.OrdinalIgnoreCase ) || x.StartsWith( "There's no" ) ).Distinct().Take( 5 ).ToArray();
		throw new InvalidOperationException( $"{problem} (exit code {process.ExitCode}), see the console.\n{string.Join( "\n", errors.Length > 0 ? errors : lines.TakeLast( 5 ) )}" );
	}

	private void AddAndroidIssue( string issue )
	{
		Logger.Warning( issue );

		if ( _androidIssues.Count == MaxAndroidIssues ) _androidIssues.Add( "There are more, see the console" );
		if ( _androidIssues.Count < MaxAndroidIssues ) _androidIssues.Add( issue );
	}

	private void AndroidProgress( string operation, float fraction )
	{
		Logger.Info( operation );
		if ( OnProgressChanged is null ) return;

		UpdateProgress( new ExportProgress
		{
			ProgressFraction = fraction,
			CurrentOperation = operation,
			BuildIssues = _androidIssues.ToArray()
		} );
	}

	/// <summary>
	/// Fails the export if the apk couldn't start: without its native libraries or some of its content it installs, then closes.
	/// </summary>
	internal static void ValidateApk( string path, string packed )
	{
		using var apk = ZipFile.OpenRead( path );
		var entries = apk.Entries.Select( x => x.FullName ).ToHashSet();

		var content = new[] { "core", "game" }.Select( x => Path.Combine( packed, x ) ).Where( Directory.Exists )
			.SelectMany( x => Directory.EnumerateFiles( x, "*", SearchOption.AllDirectories ) )
			.Select( x => $"assets/{Path.GetRelativePath( packed, x ).Replace( '\\', '/' )}" );

		var missing = new[] { "AndroidManifest.xml", "lib/arm64-v8a/libsboxportable.so", "lib/arm64-v8a/libsboxaudio.so", "lib/arm64-v8a/libphonon.so", "lib/arm64-v8a/libbox3d.so", "assets/game/project.sbproj" }
			.Concat( content ).Where( x => !entries.Contains( x ) ).ToArray();

		if ( missing.Length > 0 )
			throw new InvalidDataException( $"{path} has no {string.Join( ", ", missing.Take( 5 ) )}{(missing.Length > 5 ? $" and {missing.Length - 5} more" : "")}, so the game wouldn't run" );
	}
}
