#!/bin/bash
# Builds BepInEx 6 (IL2CPP, macOS x64) with the fixes that let it start inside a Mac app
# (mac/bepinex/*.patch) and hook the game there (mac/dobby/*.patch, for its hook library).
# Same sources as the be.793 that Museum uses on Windows. Needs a Mac with git, the .NET 8 SDK, cmake and Xcode's
# command line tools, and nuget.bepinex.dev, so CI runs it.
#
#   tools/build-mac-bepinex.sh <new out dir>
#       -> <out>/BepInEx-Museum-macos-x64.zip             the loader, to unpack into the game folder
#       -> <out>/BepInEx-Museum-macos-x64-unpatched.zip   only with WITH_UNPATCHED=1: without the fixes, for the test
#       -> <out>/refs/                                    reference DLLs the loader test uses in place of the game's
# It deletes nothing: the out dir must not exist yet, and its work stays in a new temporary folder.
# macos-bundle-paths.patch is BepInEx pull request 1407 (issue 1373); macos-detect.patch is ours: .NET reports macOS as "Unix",
# which BepInEx took for Linux. Drop each once a BepInEx build has it.
# rosetta-code-patch.patch is ours: Dobby swapped in a patched memory page, and Rosetta went on running the old code.
# free-pages-only.patch is ours: Dobby could map its own pages over memory in use, which crashed the game.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:?usage: build-mac-bepinex.sh <new out dir>}"
[ ! -e "$OUT" ] || { echo "build-mac-bepinex.sh: $OUT already exists" >&2; exit 1; }
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"
COMMIT=dbc82f05b8ea34833de5b6a723eb60dd8398e0b1      # 6.0.0-be.793, as in museum/tools/cloud-setup.sh
DOORSTOP=4.6.0 DOBBY=1.0.5 DOTNET_RT=6.0.7           # what build/Program.cs of that commit uses
W="$(mktemp -d)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

git init -q "$W/src"
git -C "$W/src" fetch -q --depth 1 https://github.com/BepInEx/BepInEx "$COMMIT"
git -C "$W/src" checkout -q FETCH_HEAD
get() { curl -fsSL --retry 3 -o "$W/$1.zip" "$2"; unzip -q "$W/$1.zip" -d "$W/$1"; }
get doorstop "https://github.com/NeighTools/UnityDoorstop/releases/download/v$DOORSTOP/doorstop_macos_release_$DOORSTOP.zip"
get dobby "https://github.com/BepInEx/Dobby/releases/download/v$DOBBY/dobby-macos.zip"
get dotnet "https://github.com/BepInEx/dotnet-runtime/releases/download/$DOTNET_RT/mini-coreclr-Release.zip"

git init -q "$W/dobby-src"
git -C "$W/dobby-src" fetch -q --depth 1 https://github.com/BepInEx/Dobby "refs/tags/v$DOBBY"
git -C "$W/dobby-src" checkout -q FETCH_HEAD
git -C "$W/dobby-src" apply "$ROOT/mac/dobby/"*.patch
# The options of Dobby's own build.yml, plus a floor that newer CMake asks for.
cmake -S "$W/dobby-src" -B "$W/dobby-build" -DCMAKE_SYSTEM_PROCESSOR=amd64 -DCMAKE_SYSTEM_NAME=Darwin -DCMAKE_OSX_ARCHITECTURES=x86_64 -DCMAKE_BUILD_TYPE=Release \
  -DDynamicBinaryInstrument=OFF -DPlugin.SymbolResolver=OFF -DCMAKE_POLICY_VERSION_MINIMUM=3.5 > "$W/dobby.log" 2>&1 \
  && cmake --build "$W/dobby-build" --target dobby >> "$W/dobby.log" 2>&1 || { tail -40 "$W/dobby.log" >&2; exit 1; }
lipo -archs "$W/dobby-build/libdobby.dylib" | grep -q x86_64 || { echo "libdobby.dylib is not an Intel build" >&2; exit 1; }

pack() {   # pack <source folder> <zip name> <libdobby>: compile it and lay it out as the official zip does
  local dist="$1-dist"
  mkdir -p "$dist/BepInEx/core" "$dist/BepInEx/patchers" "$dist/BepInEx/plugins"
  dotnet build "$1/Runtimes/Unity/BepInEx.Unity.IL2CPP/BepInEx.Unity.IL2CPP.csproj" -c Release -nologo -v q \
    -p:SolutionDir="$1/" -p:GeneratePackageOnBuild=false -p:VersionSuffix=be.793 -p:SourceRevisionId="$COMMIT"
  cp "$1/bin/Unity.IL2CPP/"*.* "$dist/BepInEx/core/"
  cp "$(find "$W/doorstop" -path '*universal*' -name 'libdoorstop.dylib' | head -1)" "$dist/"
  cp "$3" "$dist/BepInEx/core/libdobby.dylib"
  cp -R "$W/dotnet/macos-x64" "$dist/dotnet"
  cp "$1/LICENSE" "$dist/BepInEx/LICENSE-BepInEx.txt"
  (cd "$dist" && zip -q -r "$OUT/$2" .)
  echo "$OUT/$2"
}
cp -R "$W/src" "$W/fixed"
git -C "$W/fixed" apply "$ROOT/mac/bepinex/"*.patch
pack "$W/fixed" BepInEx-Museum-macos-x64.zip "$W/dobby-build/libdobby.dylib"
if [ "${WITH_UNPATCHED:-0}" = 1 ]; then pack "$W/src" BepInEx-Museum-macos-x64-unpatched.zip "$(find "$W/dobby" -name 'libdobby_x64.dylib' | head -1)"; fi

mkdir -p "$OUT/refs" "$W/gd/BepInEx/interop"
cp "$W/fixed/Runtimes/Unity/BepInEx.Unity.IL2CPP/lib/"*.dll "$OUT/refs/"
cp "$(find ~/.nuget/packages/il2cppinterop.referencelibs -name Il2Cppmscorlib.dll | head -1)" "$OUT/refs/"
# The Museum mod's preload fix, and a plugin that only reports that it was loaded.
cp -R "$W/fixed-dist/BepInEx/core" "$W/gd/BepInEx/core"; cp "$OUT/refs/"*.dll "$W/gd/BepInEx/interop/"
dotnet build "$ROOT/museum/hello/Patcher" -c Release -nologo -v q -p:GameDir="$W/gd" -o "$OUT/refs/patcher"
dotnet build "$ROOT/tests/mac/fake-il2cpp/Probe" -c Release -nologo -v q -p:GameDir="$W/gd" -o "$OUT/refs/probe"
