#!/usr/bin/env bash
# Build the TPM co-op plugin on Linux without the player's PC (see README-cloud-build.md).
# Idempotent: each step is skipped when its output is already up to date. FORCE=1 redoes everything.
#
# Env:
#   TPM_GAME_ASSEMBLY  path to GameAssembly.dll            (required for step 1)
#   TPM_METADATA       path to global-metadata.dat         (required for step 1)
#   TPM_UNITY_VERSION  default 6000.0.63f1
#   TPM_WORK           scratch dir, default $HOME/tpm-build (GameDir = $TPM_WORK/GameDir)
#   SKIP_BUILD=1       only prepare GameDir, do not build the mod projects
#   SIGDUMP=1          also write $TPM_WORK/signatures-TPS.Game.txt and signatures-TPS.Core.txt
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MUSEUM="$(cd "$HERE/.." && pwd)"
WORK="${TPM_WORK:-$HOME/tpm-build}"
GAMEDIR="$WORK/GameDir"
INTEROP="$GAMEDIR/BepInEx/interop"
CORE="$GAMEDIR/BepInEx/core"
UNITY_VERSION="${TPM_UNITY_VERSION:-6000.0.63f1}"
BEPINEX_COMMIT=dbc82f05b8ea34833de5b6a723eb60dd8398e0b1   # 6.0.0-be.793+dbc82f0
CPP2IL_VERSION=2022.1.0-pre-release.21                    # be.793 uses development.1452 (not on nuget.org)
FORCE="${FORCE:-0}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

log() { printf '\n== %s\n' "$*"; }
mkdir -p "$WORK"

# ---- 1. interop assemblies (Cpp2IL dummies -> Il2CppInterop 1.5.3) -------------------------
: "${TPM_GAME_ASSEMBLY:?set TPM_GAME_ASSEMBLY to GameAssembly.dll}"
: "${TPM_METADATA:?set TPM_METADATA to global-metadata.dat}"
STAMP="$INTEROP/.cloud-stamp"
WANT="$(sha256sum "$TPM_GAME_ASSEMBLY" "$TPM_METADATA" "$HERE/interopgen/Program.cs" "$HERE/interopgen/interopgen.csproj" | sha256sum | cut -c1-64) $UNITY_VERSION"
if [[ "$FORCE" != 1 && -f "$STAMP" && "$(cat "$STAMP")" == "$WANT" ]]; then
  log "interop assemblies up to date ($(ls "$INTEROP"/*.dll | wc -l) dlls)"
else
  log "building interopgen"
  rm -rf "$WORK/interopgen-src" && cp -r "$HERE/interopgen" "$WORK/interopgen-src"
  dotnet build "$WORK/interopgen-src/interopgen.csproj" -c Release -o "$WORK/interopgen-bin" -nologo -v q
  log "generating interop assemblies into $INTEROP (takes ~1-2 min, ~6 GB RAM)"
  rm -rf "$INTEROP"
  dotnet "$WORK/interopgen-bin/interopgen.dll" "$TPM_GAME_ASSEMBLY" "$TPM_METADATA" "$UNITY_VERSION" "$INTEROP" \
    | tee "$WORK/interopgen.log" | grep -vE '^\[Cpp2IL/' || true
  [[ -f "$INTEROP/TPS.Game.dll" && -f "$INTEROP/Il2Cppmscorlib.dll" ]] || { echo "interop generation failed, see $WORK/interopgen.log"; exit 1; }
  echo "$WANT" > "$STAMP"
fi

# ---- 2. BepInEx core: build the real be.793 sources (dbc82f0) with nuget.org packages ------
SRC="$WORK/src-bepinex/bepinex"
if [[ "$FORCE" != 1 && -f "$CORE/BepInEx.Unity.IL2CPP.dll" && -f "$CORE/.commit" && "$(cat "$CORE/.commit")" == "$BEPINEX_COMMIT" ]]; then
  log "BepInEx core up to date"
else
  log "fetching BepInEx $BEPINEX_COMMIT"
  if [[ ! -d "$SRC/.git" ]]; then
    mkdir -p "$SRC" && git -C "$SRC" init -q && git -C "$SRC" remote add origin https://github.com/BepInEx/BepInEx
  fi
  git -C "$SRC" fetch -q --depth 1 origin "$BEPINEX_COMMIT"
  git -C "$SRC" checkout -q -f FETCH_HEAD && git -C "$SRC" clean -qfdx
  # nuget.bepinex.dev / nuget.samboy.dev are unreachable: use nuget.org only, the newest Cpp2IL there,
  # and the generated Il2Cppmscorlib.dll instead of the Il2CppInterop.ReferenceLibs package.
  cp "$HERE/interopgen/nuget.config" "$SRC/nuget.config"
  P="$SRC/Runtimes/Unity/BepInEx.Unity.IL2CPP/BepInEx.Unity.IL2CPP.csproj"
  sed -i -E "s#(Samboy063\.Cpp2IL\.Core\" Version=\")[^\"]+#\1$CPP2IL_VERSION#" "$P"
  sed -i 's#<PackageReference Include="Il2CppInterop.ReferenceLibs"[^>]*/>#<Reference Include="Il2Cppmscorlib"><HintPath>$(InteropDir)/Il2Cppmscorlib.dll</HintPath><Private>False</Private></Reference>#' "$P"
  log "building BepInEx.Unity.IL2CPP (+ Core, Preloader.Core, Unity.Common)"
  dotnet build "$P" -c Release -nologo -v q -p:SolutionDir="$SRC/" -p:InteropDir="$INTEROP" -p:GeneratePackageOnBuild=false
  rm -rf "$CORE" && mkdir -p "$CORE"
  cp -r "$SRC/bin/Unity.IL2CPP/." "$CORE/"
  echo "$BEPINEX_COMMIT" > "$CORE/.commit"
fi

# ---- optional: signature dumps -----------------------------------------------------------
if [[ "${SIGDUMP:-0}" == 1 ]]; then
  log "signature dumps"
  rm -rf "$WORK/sigdump-src" && cp -r "$HERE/sigdump" "$WORK/sigdump-src"
  dotnet build "$WORK/sigdump-src/sigdump.csproj" -c Release -o "$WORK/sigdump-bin" -nologo -v q
  for a in TPS.Game TPS.Core; do
    dotnet "$WORK/sigdump-bin/sigdump.dll" "$INTEROP/$a.dll" > "$WORK/signatures-$a.txt"
    echo "  $WORK/signatures-$a.txt ($(wc -l < "$WORK/signatures-$a.txt") lines)"
  done
fi

# ---- 3. build the mod -----------------------------------------------------------------------
if [[ "${SKIP_BUILD:-0}" != 1 ]]; then
  for p in "$MUSEUM/src/TpmCoop.csproj" "$MUSEUM/hello/Patcher" "$MUSEUM/hello/Plugin"; do
    log "dotnet build $p"
    dotnet build "$p" -c Release -nologo -v q -p:GameDir="$GAMEDIR"
  done
fi
log "done. GameDir=$GAMEDIR"
