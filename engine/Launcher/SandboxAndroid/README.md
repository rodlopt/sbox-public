# s&box on Android headsets

Runs an s&box scene, with its components, physics, animation and VR, on a Quest 2. It's the engine itself: Borealis draws it on
Vulkan 1.1 and Box3D moves it. `Sandbox.Portable` stands in for engine2, whose native library isn't made for Android.

## Build

1. The engine: `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build --config Developer`
2. The shaders: `../BorealisAndroid/Shaders/build.ps1`, when a shader changed
3. The game: `pack.ps1`, which compiles `Game/Code` and gathers what the scene uses
4. The apk: `dotnet build -c Release -p:AndroidSdkDirectory=<sdk> -p:JavaSdkDirectory=<jdk>`

## Parts

| | |
|-|-|
| `GameActivity.cs` | What opens: starts `Sandbox.Portable.PortableApp` for the headset |
| `ProblemActivity.cs` | A window with the error, if that fails |
| `Package.cs` | Unpacks the apk's content on the first run |
| `Packer` | Finds the files a scene uses |
| `Content.txt` | Files the engine always needs |
| `Game` | The test scene, its code, and content it doesn't want |
| `native` | Libraries only this app needs. The rest are in `../BorealisAndroid/native` |

`native/arm64-v8a` has `libSkiaSharp.so` and `libHarfBuzzSharp.so` from the NuGet packages SkiaSharp.NativeAssets.Android
4.157.2 and HarfBuzzSharp.NativeAssets.Android 14.4.0.202 (`LICENSE-skiasharp.txt`), and `libsboxportable.so`, which is
`Sandbox.Portable/native/portable.c`:

```
<ndk>/toolchains/llvm/prebuilt/<pc>/bin/clang --target=aarch64-linux-android28 -O2 -shared -fPIC -Wl,-z,max-page-size=16384 -o libsboxportable.so portable.c
```

## What it says

`Android/data/com.sbox.scenetest/files/borealis.txt` has how long each step of starting took, the frame rate every two seconds,
once how long the GPU takes over each pass, and errors. `borealis-previous.txt` is the run's before it.

## What doesn't work yet

Sound, morphs, hitboxes, sequences and animation graphs of the older kind, and shaders that weren't compiled for phones.
