#!/bin/bash
# Builds src/Core into bin/TwoPointCoop.Core.dll (C# 6 / .NET 4.x, what Unity 2021 Mono loads).
# With the Steam transport by default: it compiles against the game's Steamworks.NET. Set NOSTEAM=1 to leave it out.
#
#   GAME_MANAGED=<TPH_Data/Managed>  folder with com.rlabrecque.steamworks.net.dll
#                                     (default /mnt/user-data/uploads/TPH/TPH_Data/Managed)
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p bin
MANAGED="${GAME_MANAGED:-/mnt/user-data/uploads/TPH/TPH_Data/Managed}"
STEAM_DLL="$MANAGED/com.rlabrecque.steamworks.net.dll"
FILES=(src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs)
ARGS=(-target:library -out:bin/TwoPointCoop.Core.dll -nowarn:0162,0168,0219,0414,0649,0169)
if [ "${NOSTEAM:-}" = "1" ]; then
  ARGS+=(-d:NOSTEAM)
elif [ -f "$STEAM_DLL" ]; then
  ARGS+=(-r:"$STEAM_DLL")
else
  echo "build-core.sh: $STEAM_DLL not found; building with -d:NOSTEAM (no Steam transport)" >&2
  ARGS+=(-d:NOSTEAM)
fi
mcs "${ARGS[@]}" "${FILES[@]}"
echo "built bin/TwoPointCoop.Core.dll"
