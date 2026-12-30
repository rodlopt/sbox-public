# Compiles the surface shaders for phones and headsets, with mobile-shaders.patch applied: their drivers take minutes over the
# whole lighting. Lights, the sun's shadow, lightmaps, probes and distance fog stay. Decals, cube maps, screen-space effects,
# DDGI, volumetric fog, light cookies and modulators, local lights' shadows and the tools' views go.
#
# The standard and skin materials' settings are all [Specialize], so each kind of material gets a shader without what it
# doesn't use. The citizens' eyes get a simple iris instead of one drawn from noise.
#
# Text, sprites, lines, interfaces, the sky, terrain, blended and glass materials are compiled with them for the same reasons.
# Glass blends with what's behind it rather than bending a copy of it.
#
# Works on a copy in game/.source2/mobile, so the PC's shaders stay as they are. Build the engine first.
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path "$PSScriptRoot/../../../../game").Path
$stage = "$game/.source2/mobile/game"

# The compiler takes the game it's in, so it's copied too
function Copy-Folder($from, $to) {
	robocopy $from $to /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
	if ($LASTEXITCODE -ge 8) { throw "Couldn't copy $from" }
}
Copy-Folder "$game/bin/managed" "$stage/bin/managed"
Copy-Folder "$game/bin/dotnet" "$stage/bin/dotnet"
Copy-Folder "$game/core/shaders" "$stage/core/shaders"
Copy-Item "$game/addons/citizen/Assets/shaders/citizen_eye*" "$stage/core/shaders"
New-Item -ItemType Directory -Force "$stage/bin/win64", "$game/.source2/mobile/engine" | Out-Null
Copy-Item "$game/bin/win64/slang*.dll" "$stage/bin/win64"

# In a repository of its own, or git apply takes the paths as this one's and skips them all
Push-Location "$stage/core/shaders"
try {
	git init -q .
	git apply --ignore-whitespace "$PSScriptRoot/mobile-shaders.patch"
	if ($LASTEXITCODE -ne 0) { throw "mobile-shaders.patch doesn't apply: the shaders it changes have changed" }
}
finally { Pop-Location }
Copy-Item "$PSScriptRoot/*.shader" "$stage/core/shaders/ui"

$built = "$game/.source2/mobile/built.txt"
if (Test-Path $built) { Remove-Item $built }
Push-Location $stage
try {
	foreach ($shader in 'standard', 'skin', 'citizen_eye', 'skinning_cs', 'sprite_ps', 'ui_cssbox_batched', 'ui_text', 'ui_text_batch', 'line', 'blendable', 'glass', 'sky', 'terrain', 'terrain_surface', 'cs_terrain_normal') {
		& "$stage/bin/managed/ShaderCompiler.exe" -slang -rebuild -only $shader
		if ($LASTEXITCODE -ne 0) { throw "$shader didn't compile" }
	}
}
finally { Pop-Location }

# The editor's exporter runs this again when a shader's source is newer
Set-Content $built (Get-Date -Format o)
