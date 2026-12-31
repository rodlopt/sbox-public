# Handoff: s&box games on Android headsets

State on 31 December 2026, for whoever works on this next. Read `README.md` beside this file first: it explains each part.
This file has what the README doesn't: decisions, traps, what is proven and what is still wrong.

## The goal

The s&box editor exports any project as an apk that runs s&box's **own** engine (the Borealis renderer and Box3D) on Quest 2 and
Quest 3. It isn't Rinten, a fork whose exporter was only an example. The native engine2 doesn't exist for Android, so
`engine/Sandbox.Portable` stands in for it in C#.

Decisions the owner made. Don't undo them without asking:

- Multiplayer has **no server** of any kind: broadcast on the local network plus the public BitTorrent DHT, then peer to peer.
- **No sharpening filter.**
- The fps counter and frame graph are always in view in exports. The left menu button opens the debug menu.
- Speed goal: a steady 75 fps on Quest 2 at 70-80% resolution, with a clear picture.
- The owner makes the commits. Don't commit or push unless asked.

The test game is ZeApes, a project of its own outside this repo. Another chat has been working on it.

## What works

Seen on both headsets: VR, scenes, animated models, physics, sound, the export from the editor, the debug menu, and multiplayer
between two homes. In the last playtest players left, rejoined and swapped hosts without a restart, joining in 1.0-1.4 s.
Quest 2 was mostly at 72-80 fps at 70%. The shadow softness setting works.

Tested on the PC only: face shapes (morphs) set by a game. They are in the last apk, but the logs can't show if they look right.

## Not committed yet

On branch `android-export`, `git status` shows these three changes, the README and this file. The full build has no warnings.

- **Face shapes:** `Sandbox.Portable/PortableEngine.Animation.cs`, `PortableEngine.Models.cs`, `PortableEngine.Meshes.cs`,
  `PortableModel.cs` and `Borealis/Pipeline/Features/MeshRenderFeature.Skinning.cs`. In the last apk.
- **Games can save files:** `Sandbox.Portable/PortableApp.cs` sets `FileSystem.Data`, `FileSystem.OrganizationData` and
  `Game.Cookies` to the app's `data` folder. Before, both headsets logged `Could not write player.json`. On the PC a setting and a
  cookie came back in the next run. An update only deletes `core`, `game` and the folder for prepared files (`Package.cs`). **Not in an apk yet.**
- **Depth chain prepared while loading:** `BackendDevice.QueuesDepthChains`, turned on in `MobileRendering.Apply`, for the 23-123 ms
  hitches of `downsample_spd`. The PC never showed that hitch, so only a headset log can prove the fix. **Not in an apk yet.**

## Where things are (under `engine/`)

| Path | What |
|------|------|
| `Launcher/SandboxAndroid/` | The app: `GameActivity.cs`, `environment.txt`, `Content.txt`, and `Packer/`, which picks a game's files and shaders |
| `Launcher/BorealisAndroid/` | Phone shaders: `ShaderSpecializer.cs`, `HalfPrecision.cs`, `Shaders/build.ps1`, `Shaders/mobile-shaders.patch` |
| `Sandbox.Portable/` | Stands in for engine2: `PortableApp.cs` (start and frame loop), `HeadsetPace.cs` (fps and resolution), `DebugMenu.cs`, `LoadingView.cs`, `PortableEngine.*.cs` |
| `Sandbox.Tools/Utility/Standalone/StandaloneExporter.Android.cs` | The export in the editor |
| `Sandbox.Engine/Platform/VR/OpenXR/XRSession*.cs` | The headset session |
| `Sandbox.Engine/Systems/Networking/Transports/Peer/` | Multiplayer without Steam |
| `Sandbox.Engine/Systems/Render/MobileRendering.cs` | Rendering choices for headsets |
| `Borealis.Backend/BackendDevice.LoadPipelines.cs` | Pipelines made before they are needed |

## Build, test, export

Close the s&box editor before a full build, because it locks the dlls. From `engine`:

```powershell
dotnet build -c Release Sandbox-Engine.slnx -p:TreatWarningsAsErrors=true -nologo -v q
```

Then reopen the editor and export the game from there. Exporting by hand is the safe way: it signs with the owner's own key.

- **Signing trap.** An apk signed with another key can't update the installed app. SideQuest then only says "Install failed
  (unknown)". An agent's sandboxed shell can see a different `%LOCALAPPDATA%`, and so make a new key. Compare the certificate with
  the last working apk before handing one over. Never copy the key around.
- The version code must be higher than that of the installed app. The last was 1049732.
- Tests need `FACEPUNCH_ENGINE` set to the `game` folder. Integration graphics tests also need `SBOX_TEST_GRAPHICS=1`.
- Vulkan tests fail when other programs add overlays. Point `VK_IMPLICIT_LAYER_PATH` at an empty folder.
- `FogAndCausticsAreVisibleFromAbove` fails without these changes too.
- Format check: `dotnet format whitespace . --folder --verify-no-changes --include <files>`.
- C# files here use CRLF. `sed -i` in Git Bash strips the CR.

PC test tools were copied to `%USERPROFILE%\Android\exporter-test-tools`: `scenetest` runs a packed game with the headset renderer,
`fakexr` is a pretend OpenXR headset, and `cutrun.sh` starts both. Their scripts still hold paths of the temporary folder they came
from, which can disappear, so fix those paths first. They haven't been run from the new place.

There is no USB connection to the headsets. The owner sideloads with SideQuest and sends back two logs per headset: `borealis.txt`
(this run) and `borealis-previous.txt` (the one before). They hold fps, GPU passes, networking, errors and how the last run ended.

## Open problems, from the last playtest

1. **Check the two fixes above** in the next logs: no `player.json` errors, and no "render thread waited" for `downsample_spd`.
2. **A Quest 3 run was aborted** (`Signaled, status 6`), cause unknown. Its log stops without a goodbye soon after leaving a room.
3. **A hitch of 57 ms** when `depthresolve` (Forward) is first drawn: "The render thread waited ... making a pipeline". It's a draw, not
   a dispatch, so the list in `BackendDevice.LoadPipelines.cs` needs its formats too. The full list stays off on headsets, as it
   would take minutes. On Quest 2, `Error when executing CommandList Vignette` was logged once, cause not found.
4. **Quest 2 in close fights with gore:** the GPU takes 20-28 ms at 70%, and still 12-19 ms at 42%. So part of the cost isn't pixels.
   About 520,000 triangles with torn bodies is the main suspect, not yet proven.
5. The first 10-15 seconds run at 10-50 fps on both headsets.
6. Quest 3 was set to 120 Hz by `debug.oculus.refreshRate`. It misses frames until it settles on every second one.
7. On Quest 2 the sound buffer slowly grew from 4 to 9 blocks in one run, which adds delay.

## Not made yet

Face shapes driven by animations, mouths that follow the voice, a keyboard in the headset, hitboxes, and old-style sequences and
animation graphs. The README's last section has the list.
