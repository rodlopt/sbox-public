#!/bin/sh
# Makes libsboxaudio.so for Android from audio.c, Opus, minimp3 and stb_vorbis, and copies Steam Audio next to it.
# build-audio.sh <ndk> <opus 1.6.1> <folder of minimp3.h> <folder of stb_vorbis.c> <steamaudio 4.8.1> <output folder>, all of
# them whole paths
set -e
here=$(cd "$(dirname "$0")" && pwd)
bin=$(ls -d "$1"/toolchains/llvm/prebuilt/*/bin)
opus=$2; minimp3=$3; stb=$4; steam=$5; out=$6
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

target="--target=aarch64-linux-android28 -fPIC -fvisibility=hidden -DNDEBUG -w"
sources=$(sed -n '/^CELT_SOURCES =/,/^$/p;/^SILK_SOURCES =/,/^$/p;/^SILK_SOURCES_FLOAT =/,/^$/p;/^OPUS_SOURCES =/,/^$/p;/^OPUS_SOURCES_FLOAT =/,/^$/p' \
	"$opus/celt_sources.mk" "$opus/silk_sources.mk" "$opus/opus_sources.mk" | grep -o '[a-zA-Z_/0-9]*\.c' | sort -u)

# Opus is compiled apart, as its headers have names in common with the rest
cd "$work"
echo "$sources" | sed "s#^#$opus/#" | xargs -P 8 -n 12 "$bin/clang" $target -O3 -c -DOPUS_BUILD -DVAR_ARRAYS -DHAVE_LRINT -DHAVE_LRINTF \
	-I"$opus/include" -I"$opus/celt" -I"$opus/silk" -I"$opus/silk/float" -I"$opus/src" -I"$opus" -I"$opus/dnn"
"$bin/clang" $target -O3 -c -I"$opus/include" -I"$minimp3" -I"$stb" -I"$steam/include" "$here/audio.c"
"$bin/clang" --target=aarch64-linux-android28 -shared -Wl,-z,max-page-size=16384 -Wl,--gc-sections -Wl,--no-undefined -s \
	-o "$out/libsboxaudio.so" *.o -L"$steam/lib/android-armv8" -lphonon -laaudio -lm -llog
"$bin/llvm-strip" --strip-unneeded -o "$out/libphonon.so" "$steam/lib/android-armv8/libphonon.so"
