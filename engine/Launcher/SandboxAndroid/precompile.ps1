# Compiles assemblies to ARM64 ahead of time. The Android SDK only does that for trimmed apps, and the engine can't be trimmed,
# so the headset would compile all of it while it starts. The .dlls keep their IL: code the runtime wants to optimize more still can be.
param( [string] $Compiler, [string] $Framework, [string] $References, [string] $GameFolder, [string] $Out, [string] $Files )

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null

# A game's assemblies name each other
$game = if ($GameFolder) { "-r `"$GameFolder/*.dll`"" } else { '' }

# Every Quest and any phone the engine can run on has these
$sets = 'armv8.2-a,lse,dotprod,rdma,aes,crc,sha1,sha2,rcpc'
$waiting = [Collections.Generic.Queue[string]]::new()
foreach ($file in $Files.Split( ';' )) {
	$source = Get-Item $file
	$result = Get-Item "$Out/$($source.Name)" -ErrorAction SilentlyContinue
	if (-not $result -or $result.LastWriteTimeUtc -lt $source.LastWriteTimeUtc -or $result.LastWriteTimeUtc -lt (Get-Item $PSCommandPath).LastWriteTimeUtc) { $waiting.Enqueue( $source.FullName ) }
}

$running = @()
while ($waiting.Count -or $running) {
	while ($waiting.Count -and $running.Count -lt 3) {
		$file = $waiting.Dequeue()
		$name = [IO.Path]::GetFileName( $file )
		$start = [Diagnostics.ProcessStartInfo]::new( $Compiler )
		$start.Arguments = "`"$file`" -r `"$Framework/*.dll`" -r `"$References/*.dll`" $game --targetos android --targetarch arm64 --instruction-set $sets -O --parallelism 4 -o `"$Out/$name.new`""
		$start.UseShellExecute = $false
		$start.CreateNoWindow = $true
		$running += [pscustomobject]@{ Name = $name; Process = [Diagnostics.Process]::Start( $start ) }
	}
	Start-Sleep -Milliseconds 50
	$finished = @($running | Where-Object { $_.Process.HasExited })
	foreach ($done in $finished) {
		if ($done.Process.ExitCode -ne 0) { throw "$($done.Name) couldn't be compiled ahead of time" }
		Move-Item -Force "$Out/$($done.Name).new" "$Out/$($done.Name)"
	}
	$running = @($running | Where-Object { $_ -notin $finished })
}
