#!/bin/bash
# Game-free tests of the Two Point Campus co-op layer: builds campus/bin/campus-test.exe from the shared Core,
# campus/src/Shared and campus/tests with mcs (C# 6, -d:NOSTEAM) and runs it with mono. No game files needed.
#
#   campus/tools/test.sh           build and run
#   campus/tools/test.sh --build   build only
set -euo pipefail
cd "$(dirname "$0")/../.."
mkdir -p campus/bin
FILES=(src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs src/Shared/*.cs campus/src/Shared/*.cs campus/tests/*.cs tests/FakeSteam.cs tests/FakeFlatSteam.cs)
mcs -langversion:6 -nowarn:0162,0168,0219,0414,0649,0169 -d:NOSTEAM -r:System.Core -out:campus/bin/campus-test.exe "${FILES[@]}"
[ "${1:-}" = "--build" ] && exit 0
mono campus/bin/campus-test.exe
python3 -I campus/tools/il2cpp-names-test.py > /dev/null && echo "IL2CPP-NAMES PASSED"
# Type-check the BepInEx plugin (src/Game) against API stand-ins: catches our own mistakes, not game or API name drift.
W=-nowarn:0162,0168,0219,0414,0649,0169
mcs -langversion:6 $W -target:library -out:campus/bin/stub-unity.dll campus/tools/typecheck/UnityStubs.cs
mcs -langversion:6 $W -target:library -r:unitycore=campus/bin/stub-unity.dll -out:campus/bin/stub-bepinex.dll campus/tools/typecheck/ApiStubs.cs
mcs -langversion:6 $W -target:library -r:unitycore=campus/bin/stub-unity.dll -out:campus/bin/stub-modules.dll campus/tools/typecheck/ModuleStubs.cs
mcs -langversion:6 $W -d:NOSTEAM -r:System.Core -r:unitycore=campus/bin/stub-unity.dll -r:campus/bin/stub-bepinex.dll -r:campus/bin/stub-modules.dll -target:library -out:campus/bin/typecheck.dll \
  src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs src/Shared/*.cs campus/src/Shared/*.cs campus/src/Game/*.cs
echo "TYPECHECK OK (campus/src/Game against API stand-ins)"
