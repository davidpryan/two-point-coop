#!/usr/bin/env bash
# Checks every Harmony patch target of the built plugin for shared native code (IL2CPP identical-code folding).
# Needs cloud-setup.sh to have run (Cpp2IL dummy assemblies in $TPM_WORK/dummy) and the plugin built.
#   museum/tools/patchcheck.sh            exit 1 if a patch hooks code shared with other methods (see patchcheck/allow.txt)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="${TPM_WORK:-$HOME/tpm-build}"
dll="${1:-$here/../src/bin/Release/TpmCoop.dll}"
out="$work/patchcheck-bin"
dotnet build "$here/patchcheck/patchcheck.csproj" -c Release -o "$out" -v q -nologo >/dev/null
rm -rf "$here/patchcheck/bin" "$here/patchcheck/obj"
g="$work/GameDir/BepInEx"
rc=0
dotnet "$out/patchcheck.dll" "$dll" "$work/dummy" "$g/core" "$g/interop" > "$work/patchcheck.txt" || rc=$?
grep -v '^ok' "$work/patchcheck.txt" || true
exit "$rc"
