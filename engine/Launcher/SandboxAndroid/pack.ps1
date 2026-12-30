# Compiles the test game's code and gathers its content for the apk. Any other game is exported from the editor (README.md).
# Build the engine, and the shaders with ../BorealisAndroid/Shaders/build.ps1, first.
#
# Ready is the folder of an app that ran the same content, for this one to start with the shaders it made instead of making
# them again: shaders, and .source2/borealispipelines/surface-pipelines.txt.
param( [string[]] $Scenes = @(), [string] $Ready )

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path "$PSScriptRoot/../../../game").Path
$mobile = "$game/.source2/mobile/game/core"
if (-not (Test-Path "$mobile/shaders/standard.shader_c")) { throw 'Run ../BorealisAndroid/Shaders/build.ps1 first' }

foreach ($project in 'Packer/Packer.csproj', 'Game/SceneTestGame.csproj') {
	dotnet build -c Release -nologo -v q "$PSScriptRoot/$project"
	if ($LASTEXITCODE -ne 0) { throw "$project didn't build" }
}

& "$PSScriptRoot/Packer/bin/Release/net11.0/AndroidPacker.exe" $game "$PSScriptRoot/obj/packed" `
	-project "$PSScriptRoot/Game/scenetest.sbproj" -code "$PSScriptRoot/Game/bin" `
	-content "$game/addons/content/Assets" -content "$game/addons/citizen/Assets" -content "$game/addons/benchmark/Assets" -content "$game/addons/flatgrass/Assets" -content "$PSScriptRoot/Game/Assets" `
	-replace $mobile -keep "$PSScriptRoot/Content.txt" -keep "$PSScriptRoot/Game/Content.txt" @Scenes
if ($LASTEXITCODE -ne 0) { throw "The content couldn't be packed" }

$to = "$PSScriptRoot/obj/packed/ready"
if (Test-Path $to) { Remove-Item -Recurse -Force $to }
if ($Ready) {
	New-Item -ItemType Directory -Force "$to/shaders" | Out-Null
	Copy-Item "$Ready/shaders/*.0" "$to/shaders"

	# The list has the paths of the folder it's from. Package.cs puts the app's in front
	$list = Get-Content "$Ready/.source2/borealispipelines/surface-pipelines.txt" | ForEach-Object {
		$file, $rest = $_ -split "`t", 2
		if ($rest) { "$(($file -replace '^.*[\\/](?=(core|game)[\\/])') -replace '\\', '/')`t$rest" } else { $file }
	}
	[IO.File]::WriteAllLines("$to/surface-pipelines.txt", [string[]] $list)
	"$((Get-ChildItem "$to/shaders").Count) ready shaders, $($list.Count - 1) pipelines"
}
