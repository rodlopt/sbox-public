# libbox3d.so

[Box3D](https://github.com/erincatto/box3d) at `804557e`, MIT (`LICENSE-box3d.txt`), with `box3d-motion-locks.patch` applied. Built with NDK r30 and stripped:

```
git -C box3d apply --ignore-whitespace <here>/box3d-motion-locks.patch
cmake -S box3d -B build -G Ninja -DCMAKE_TOOLCHAIN_FILE=<ndk>/build/cmake/android.toolchain.cmake -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-28 -DCMAKE_BUILD_TYPE=Release -DCMAKE_C_FLAGS=-DB3_MAX_WORLDS=4096 -DBUILD_SHARED_LIBS=ON -DBOX3D_SAMPLES=OFF -DBOX3D_UNIT_TESTS=OFF -DBOX3D_VALIDATE=OFF
cmake --build build
llvm-strip --strip-unneeded -o arm64-v8a/libbox3d.so build/bin/libbox3d.so
```

`Physics/Box3D.cs` has to match its headers.

The patch brings back `b3Body_SetMotionLocks`, which Box3D replaced with a joint in `31d0e31`. s&box's bodies behave like the old locks: with
the joint, a walking NPC could catch on the seam between two level blocks. `B3_MAX_WORLDS` is raised because every scene has its own physics world.

# libspirv_specialize.so

[SPIRV-Tools](https://github.com/KhronosGroup/SPIRV-Tools)' optimizer behind the two functions `ShaderSpecializer.cs` calls, Apache 2.0 (`LICENSE-spirv-tools.txt`). Built from the source in NDK r30, with `spirv_specialize` copied to a folder named `jni`:

```
ndk-build NDK_PROJECT_PATH=<folder with jni>
```

# openxr_loader_for_android-1.1.65.aar

Not in the repo: Khronos' [OpenXR loader](https://central.sonatype.com/artifact/org.khronos.openxr/openxr_loader_for_android), Apache 2.0, SHA-1
`b81c1049f63302428fbf473d1b310de51c32b969`. The build looks for it in `openxr-loader-1.1.65` beside the Android SDK, or where
`-p:OpenXrLoader=` says.

## In a headset

`HeadsetActivity` is what opens. On a headset `Headset/HeadsetRenderer.cs` draws the physics scene around the player with
s&box's own OpenXR code, which is compiled in from `Sandbox.Engine/Platform/VR/OpenXR`; `Headset/EngineTypes.cs` stands in
for what that uses of the engine. When OpenXR finds no headset, or that fails, `MainActivity` shows the scenes flat with the reason
above them, after the self-test and speed test below. `--ez flat true` opens that one without trying the headset.

A or X starts the scene over, B or Y hides the numbers, clicking a thumbstick changes how much edges are smoothed. It asks for 72 Hz, and draws smaller when the GPU
makes it miss frames. The numbers are also in `borealis.txt`, and those of the run before in `borealis-previous.txt`.

## Speed test

The first time a build runs flat, after the self-test, `SpeedTest.cs` finds the fastest way for the GPU to draw: it starts from
`RenderChoices.ForMobile`, tries each change in its list against the best so far, offscreen, and keeps those that are faster
and still draw the scene. Ones that look worse are only kept until a frame takes 2.5 ms. Each change and what it is compared
to take turns, as the clocks change all the time. What it measured, how long the GPU takes over each pass and the clocks are
in `borealis.txt`, with `Speed before.png` and `Speed after.png` beside it, in
`Android/data/com.sbox.borealistest/files`. The log also says why the app ended the last times, when Android knows.

The screen shows 72 to 120 frames a second whatever the renderer could draw, so both are on screen.
