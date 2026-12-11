#!/bin/bash
# Self-test of tools/fingerprint on two tiny assemblies (tests/fingerprint/v1.cs, v2.cs) compiled with mcs. About 3 s. Skips (exit 0) without Mono.Cecil.
set -euo pipefail
cd "$(dirname "$0")/../.."
CECIL="$(find /usr/lib/mono -name Mono.Cecil.dll 2>/dev/null | sort | tail -1 || true)"
[ -n "$CECIL" ] || { echo "fingerprint selftest: skipped (no Mono.Cecil)"; exit 0; }
W=bin/fingerprint/selftest; rm -rf "$W"; mkdir -p "$W/g1" "$W/g2"
cp "$CECIL" "$W/"
mcs -langversion:6 -r:"$W/Mono.Cecil.dll" -out:"$W/fingerprint.exe" tools/fingerprint/Fingerprint.cs
mcs -target:library -out:"$W/g1/Assembly-CSharp.dll" tests/fingerprint/v1.cs
mcs -target:library -out:"$W/g2/Assembly-CSharp.dll" tests/fingerprint/v2.cs
mono "$W/fingerprint.exe" make-type "$W/g1" "$W/fp.txt" 1.0 Fx.Foo
FP="mono $W/fingerprint.exe"
fail=0; expect() { grep -q -- "$2" "$1" || { echo "FAIL: expected '$2' in $1"; fail=1; }; }
$FP check "$W/fp.txt" "$W/g1" > "$W/same.txt"; expect "$W/same.txt" "missing 0, signature changed 0, body changed 0, unchanged 6"
set +e; $FP check "$W/fp.txt" "$W/g2" > "$W/new.txt"; rc=$?; set -e
[ $rc = 1 ] || { echo "FAIL: check exit code $rc, expected 1"; fail=1; }
expect "$W/new.txt" "missing 3, signature changed 1, body changed 1, unchanged 1"
expect "$W/new.txt" "MISSING M T:Renamed"; expect "$W/new.txt" "MISSING M T:Moved"; expect "$W/new.txt" "MISSING M T:Gone"
expect "$W/new.txt" "SIGNATURE CHANGED M T:Sig"; expect "$W/new.txt" "BODY CHANGED M T:Hello"
$FP suggest "$W/fp.txt" "$W/g2" "$W/sugg.md" > /dev/null
expect "$W/sugg.md" 'Fx.Foo::Renamed2(System.String,System.Int32)System.String`: same type, renamed'
expect "$W/sugg.md" 'Fx.Bar::Moved(System.Double)System.Double`: moved from Fx.Foo'
[ $fail = 0 ] && echo "fingerprint selftest: ok" || exit 1
