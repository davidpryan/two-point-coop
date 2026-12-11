#!/bin/bash
# Mod versions in one place.
#
#   tools/version.sh                       print both versions
#   tools/version.sh hospital|museum|campus   print one (used by tools/package.sh)
#   tools/version.sh --check               exit 1 if the copies of a version disagree or CHANGELOG.md has no entry for it
#   tools/version.sh set hospital 0.9.0    stamp Info.json and src/Mod/Main.cs
#   tools/version.sh set museum 0.2.0      stamp museum/src/Plugin.cs
#   tools/version.sh set campus 0.1.1      stamp campus/src/Game/Plugin.cs
#
# Hospital: Info.json "Version" (what Unity Mod Manager shows) and Main.ModVersion (what the host compares on join) must match.
# Museum: Plugin.Version (BepInPlugin attribute and join check). Campus: campus/src/Game/Plugin.cs Version, the same way.
set -euo pipefail
cd "$(dirname "$0")/.."
INFO=Info.json MAIN=src/Mod/Main.cs PLUGIN=museum/src/Plugin.cs CAMPUS=campus/src/Game/Plugin.cs
info_ver()   { sed -n 's/^ *"Version": *"\([^"]*\)".*/\1/p' "$INFO" | head -1; }
main_ver()   { sed -n 's/.*const string ModVersion = "\([^"]*\)".*/\1/p' "$MAIN" | head -1; }
museum_ver() { sed -n 's/.*const string Version = "\([^"]*\)".*/\1/p' "$PLUGIN" | head -1; }
campus_ver() { sed -n 's/.*const string Version = "\([^"]*\)".*/\1/p' "$CAMPUS" | head -1; }
valid() { [[ "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; }

case "${1:-}" in
  "") echo "hospital $(info_ver)"; echo "museum $(museum_ver)"; echo "campus $(campus_ver)" ;;
  hospital) info_ver ;;
  museum) museum_ver ;;
  campus) campus_ver ;;
  --check)
    bad=0
    hi=$(info_ver); hm=$(main_ver); mu=$(museum_ver); ca=$(campus_ver)
    for v in "$hi" "$hm" "$mu" "$ca"; do valid "$v" || { echo "version.sh: '$v' is not X.Y.Z" >&2; bad=1; }; done
    [ "$hi" = "$hm" ] || { echo "version.sh: $INFO says $hi but $MAIN says $hm (run tools/version.sh set hospital <v>)" >&2; bad=1; }
    grep -q "^## Hospital $hi\b" CHANGELOG.md || { echo "version.sh: CHANGELOG.md has no '## Hospital $hi' entry" >&2; bad=1; }
    grep -q "^## Museum $mu\b" CHANGELOG.md || { echo "version.sh: CHANGELOG.md has no '## Museum $mu' entry" >&2; bad=1; }
    grep -q "^## Campus $ca\b" CHANGELOG.md || { echo "version.sh: CHANGELOG.md has no '## Campus $ca' entry" >&2; bad=1; }
    [ $bad = 0 ] && echo "versions ok: hospital $hi, museum $mu, campus $ca"
    exit $bad ;;
  set)
    what="${2:?usage: version.sh set hospital|museum X.Y.Z}"; v="${3:?usage: version.sh set hospital|museum X.Y.Z}"
    valid "$v" || { echo "version.sh: '$v' is not X.Y.Z" >&2; exit 2; }
    case "$what" in
      hospital)
        sed -i.bak "s/^\( *\"Version\": *\"\)[^\"]*\"/\1$v\"/" "$INFO"
        sed -i.bak "s/\(const string ModVersion = \"\)[^\"]*\"/\1$v\"/" "$MAIN"
        rm -f "$INFO.bak" "$MAIN.bak" ;;
      museum)
        sed -i.bak "s/\(const string Version = \"\)[^\"]*\"/\1$v\"/" "$PLUGIN"; rm -f "$PLUGIN.bak" ;;
      campus)
        sed -i.bak "s/\(const string Version = \"\)[^\"]*\"/\1$v\"/" "$CAMPUS"; rm -f "$CAMPUS.bak" ;;
      *) echo "version.sh: hospital, museum or campus" >&2; exit 2 ;;
    esac
    echo "$what -> $v. Add a '## $(tr '[:lower:]' '[:upper:]' <<< "${what:0:1}")${what:1} $v' entry to CHANGELOG.md." ;;
  *) sed -n '2,10p' "$0"; exit 2 ;;
esac
