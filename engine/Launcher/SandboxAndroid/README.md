# s&box on Android headsets

Runs an s&box game, with its components, physics, animation and VR, on a Quest 2 or 3. It's the engine itself: Borealis draws it on
Vulkan 1.1 and Box3D moves it. The Quest 3 has Vulkan 1.3 but is used the same way (`DeviceOptions.PreferVulkan11`). `Sandbox.Portable` stands in for engine2, whose native library isn't made for Android.

## Export a game

In the editor, export the project as for Windows and choose **Android (Meta Quest)** as the platform. It makes `<name>.apk`, to
sideload onto a headset in developer mode. The game opens with its Startup Scene, and needs these on the PC:

- s&box built from this repository, since the app is built from its source
- the .NET 11 SDK on the path, with `dotnet workload install android`
- the Android SDK with its platform-tools, in `ANDROID_HOME` or where Android Studio puts it
- a JDK from 21 to 25, in `JAVA_HOME` or where installers put it
- `openxr_loader_for_android-1.1.65.aar` from Maven Central (org.khronos.openxr), in `openxr-loader-1.1.65` beside the Android SDK's folder

The first export compiles the engine's shaders for headsets too, which takes some minutes. What an export makes on the way stays in
`%TEMP%/sbox-android/<package id>` for the next one. The apk is signed with the PC's debug key: a headset takes it, a store doesn't,
and one from another PC doesn't install over it.

A game made for VR (a `CameraComponent` with a `TargetEye`, `VRTrackedObject`, `Input.VR`) works as it does on a PC. In any other the
head looks around from the game's camera, and the controllers are a gamepad: sticks, triggers and buttons are where they'd be on
one, and the grips are its shoulder buttons (`HeadsetGamepad`). So a game needs gamepad bindings to be played.
Its `ScreenPanel`s float in front of the player (`HeadsetScreen`); when something on them wants the mouse, the right controller points
at it, its trigger clicks and its stick scrolls.

Assets go with it that the project publishes, that its code names in a string (or starts to, as in `$"materials/{color}.vmat"`), or that those use. Its own shaders are compiled again
against the lighter engine shaders. One from the cloud that came without its source can't be, and the export says so.

## Build the test scenes

1. The engine: `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build --config Developer`
2. The shaders: `../BorealisAndroid/Shaders/build.ps1`, when a shader changed
3. The game: `pack.ps1`, which compiles `Game/Code` and gathers what the scene in `Game/scenetest.sbproj` uses
   With `-Ready <folder>` the app starts with the shaders another one made that ran the same content, rather than making them
   on the headset, which takes one to three seconds each on a Quest 2
4. The apk: `dotnet build -c Release -p:AndroidSdkDirectory=<sdk> -p:JavaSdkDirectory=<jdk>`

## Parts

| | |
|-|-|
| `GameActivity.cs` | What opens: starts `Sandbox.Portable.PortableApp` for the headset |
| `ProblemActivity.cs` | A window with the error, if that fails |
| `Package.cs` | Unpacks the apk's content on the first run |
| `Packer` | Finds the files a game uses, makes simpler versions of its meshes, and writes what the app and Android need to know of it |
| `Content.txt` | Files the engine always needs |
| `Game` | The test scenes, their code, and content they don't want: `flatgrass` is the map with a tour of it, `quest` a small one |
| `environment.txt` | How soon the runtime optimizes what `precompile.ps1` made |
| `precompile.ps1` | Compiles the engine and the game for the headset's processor ahead of time, as part of the apk |
| `native` | Libraries only this app needs. The rest are in `../BorealisAndroid/native` |

`native/arm64-v8a` has `libSkiaSharp.so` and `libHarfBuzzSharp.so` from the NuGet packages SkiaSharp.NativeAssets.Android
4.157.2 and HarfBuzzSharp.NativeAssets.Android 14.4.0.202 (`LICENSE-skiasharp.txt`), and `libsboxportable.so`, which is
`Sandbox.Portable/native/portable.c`:

```
<ndk>/toolchains/llvm/prebuilt/<pc>/bin/clang --target=aarch64-linux-android28 -O2 -shared -fPIC -Wl,-z,max-page-size=16384 -o libsboxportable.so portable.c
```

`libsboxaudio.so` is `Sandbox.Portable/native/audio.c` with Opus 1.6.1, minimp3 and stb_vorbis in it, and `libphonon.so` is Steam
Audio 4.8.1 without its symbols (`LICENSE-audio.txt`). `Sandbox.Portable/native/build-audio.sh` makes both.

## While it loads

The headset itself shows `vr_splash.png` from when the app is opened until it draws: the export's startup image, or the game's name.
Then `LoadingView` shows the project's Loading Scene (project settings, or the export window), which can read how far it is from
`LoadingScreen`, or the startup image and the game's name over a bar. It stays until the game's scene is loaded and was drawn
behind it with all its shaders compiled, for 8 seconds at most, and comes back when the game loads another scene.

A Loading Scene needs a camera and should be small: it loads itself first, without anything to see but the splash. It can't be the
scene the game starts with, and the log says so when it is.

## Sound

The engine's mixer is C# and runs as it does on a PC, with the project's own mixers. What it has in engine2 is in `audio.c`: decoders
for the formats sounds are compiled to, Steam Audio for where a sound is, the rooms' reverb and effects, and AAudio for the
headset's speakers. The ears are where the head is. While the headset is off the game is silent.

The mixer works 46 ms ahead, and 12 ms more each time the log says there were gaps. On a PC `SBOX_AUDIO_WAV` names a file to
record what `PortableApp` plays.

## Voices

Voice chat is the engine's own: `VoiceManager` listens, evens out how loud it is and packs it as on a PC, so the packets are the same.
A game's `Voice` components say who hears whom and from where, and without any everyone hears everyone, unless the project
turned voice chat off. `audio.c` has the microphone (AAudio, without what the headset's own speakers play) and Opus.

Android asks the player for the microphone when the game first wants to listen: when there's a session, even with nobody else in
it, or a `Voice` of the player's own. The game goes on meanwhile, and without a microphone if they say no. It's closed while the
headset is off.

A headset has no key to hold to talk, so the microphone is open and what's louder than -50 dB is sent. A game that has a gamepad
button for its `voice` action, and isn't made for VR, keeps push to talk. For a button in VR, set the `Voice`'s mode to Manual and
switch its `IsListening`, or disable it to mute the player. The log says whether the microphone is open, how
loud it was and whether it was sent. On a PC `SBOX_MICROPHONE_WAV` names a file to say instead: 16 bits, one channel, 48000 Hz.

## How fast it goes

`HeadsetPace` draws the eyes smaller when the GPU misses frames, or at once when they take much too long, and larger when there's
time left. It asks for a faster display (72 to 120 Hz) only where that leaves the eyes at 90% of the headset's size or more. When the
display is as fast as it goes and there's still time, it draws more pixels than the headset asks for, up to 130%
(`MobileRendering.LargestEyeScale`), as headsets ask for less than their display has. What it ended with is in `pace.txt` for the next start, which is at 70% at the least. When the display stays at another rate than it was asked for, it aims for a picture every second frame or so. The
log says each time and why. Both eyes share the sun's shadows.

Where the driver has VK_EXT_fragment_density_map for ordinary images, the edges of an eye, which the lenses blur, are drawn with a
half or a quarter of the pixels each way (`DensityMaps`). The app compares the GPU's time with and without in the first view it
settles in and keeps what's faster. If it ends soon after trying that, it leaves it out from then on: `coarser-edges.txt` in its own
folder says `fail`.

Meshes have simpler versions of themselves for further away, made by `Packer` (`MeshletCooker`), which a headset draws from by how
large they are in the picture. The main building of flatgrass is 400,000 triangles without them and 150,000 with.

What a material says of its surface is a storage buffer on a PC. Shaders are changed to read it as a uniform buffer here
(`MaterialUniforms`), which an Adreno keeps close by.

Pixel shaders are marked with what 16 bits are enough for (`HalfPrecision`), which an Adreno works out twice as fast. Only values
known to be small are: `MobileRange` in the shaders bounds the ones that come from a buffer.
What goes into an instruction has to fit too, not only what comes out: a `frac` of 250,000 is small, but the 250,000 becomes infinite in
16 bits, and the surface black.

The texts of `TextRenderer` are drawn into textures once they stay the same for half a second, and those that follow each other are one
draw (`TextBatch`, `ui_text_batch.shader`). On a PC each is its own draw, which works out in every pixel which letters it is in.

What a surface costs an Adreno goes by how much code its shader has, more than by how much of it runs: the first flatgrass took a
Quest 2 180 ms with shaders of 50 to 88 KB. `mobile-shaders.patch` and the switches the renderer sets (`NoFog`,
`NoClusteredLights`) keep them to 30 to 47 KB. A switch has to be in `BorealisVulkanFrame.ViewSettings` for the ground, lines and text to
get it.

## The debug menu

The menu button of the left controller opens it above that hand, in every exported game. It shows the frame rate, what the GPU and
the CPU take, which of them holds the game back and the size of the eyes, and has switches for the resolution, the display's rate,
MSAA, texture filtering and sharpness, shadows, model detail and more. Point at a row with the right controller and pull the
trigger, left or right of the value, or use its stick and A. The left hand still plays the game.

The frame rate and a graph of the last 150 frames are always in view, from the start. Green frames were in time and red ones late, the
white line is what a frame may take, and the blue and yellow lines are what the GPU and the CPU took. Each bar is the worse of two frames. Hold the menu button for half a
second for the frame rate without the graph, and again for neither. "Always in view" in the menu does the same.

Each change says what it did to the GPU's time. "Measure every setting" tries the lowest value of each in about 45 seconds and shows what it
saves; stand still meanwhile. It says "can't tell" where the time changed more by itself. All of it is in the log too.

The size of the eyes and the display's rate stay as they are while it's open, or while one of them is chosen there. Nothing is kept for the
next start, so a bad choice can't lock anyone out. `PortableApp.DebugMenu = false` in `GameActivity` leaves the menu out of a game for
players. `DebugMenu` is what draws it.

## What keeps it fast

A frame is drawn on the engine's render thread while the main thread already runs the next one, so the CPU's time is the longer of the
two and not their sum. `borealis.txt` says "drawing X ms beside it". What the scene changes meanwhile is kept apart from the frame being
drawn (`RenderSync`). `PortableApp.DrawsBeside = false` does one after the other again, to see whether a fault comes from it.

A headset's GPU draws in tiles, and each time a pass is left and taken up again all of them are written out and read back. So an eye is
one pass with MSAA or without (`BackendDevice.KeepsScopes`), and a character's vertices are worked out once for both eyes and mirrors
(`GpuDevice.SharedSkinningFrame`). Code that reads the picture while the scene is drawn breaks that up.

Interfaces are drawn with a simpler shader where they are only plain boxes and letters (`PainterBatcher.SeparatesSimple`, `D_SIMPLE_BOX`).

The display goes to 80 Hz from 70% of the headset's size on, and faster than that from 90% on (`HeadsetPace`).

Fur, hair and leaves are layers of cutouts. Without MSAA their depth is drawn before their colour, in the same pass, so that only the
nearest is lit (`MeshRenderFeature.CutoutsDepthFirst`, "Light fur and leaves once" in the menu).

## Playing with others

The engine's lobbies, connections and host changes work without Steam (`Sandbox.Engine/Systems/Networking/Transports/Peer`), so a game
that uses `Networking` needs no change. There's no server: players on the same network ask everyone on it, and others find each
other in BitTorrent's distributed hash table, where the app leaves its address under a key made from `PortableApp.Ident` while it has a
lobby or looks for one (`PeerMeeting`). Whoever knows the ident can find the addresses of those who play it.
`PortableApp.Internet = false` leaves that out. What players send each other is encrypted.

Two routers that both give each connection its own port, as some mobile and shared ones do, don't let players through to each
other. For those `../LobbyServer` can pass things on, if someone runs it: `PortableApp.LobbyServer` is its address.
Exported games can't meet players on Steam.

In `flatgrass` players look for each other after the tour, or when A is pressed to end it.

## What it says

`Android/data/<package id>/files/borealis.txt` (`com.sbox.scenetest` for the test scenes) has how long each step of starting took, the frame rate every two seconds,
now and then how long the GPU takes over each pass and what the CPU does, and errors. `borealis-previous.txt` is the run's before it.

## What doesn't work yet

Mouths that move to voices and to sounds which weren't compiled with their shapes, the headset's keyboard, morphs that animations move (games can set them), hitboxes, sequences and animation graphs of the older kind, and shaders that weren't compiled for phones.
