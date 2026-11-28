#!/usr/bin/env bash
# Builds a portable Windows copy of MintHeimLoader from Linux: unzip it anywhere and run MintHeimLoader.exe.
# The .NET runtime is included, so nothing needs installing, and everything the app stores (profiles, downloaded
# mods, settings) goes into a "data" folder next to the program (see AppPaths). Delete portable.txt to keep that
# data in %LOCALAPPDATA%\MintHeimLoader instead.
# Output: artifacts/MintHeimLoader-<version>-win-x64.zip     Usage: packaging/publish-windows.sh [version] [rid]
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:-1.0.0}"
rid="${2:-win-x64}"
case "$rid" in
    win-x64|win-arm64) ;;
    *) echo "Unsupported runtime '$rid' (use win-x64 or win-arm64)." >&2; exit 1 ;;
esac

name="MintHeimLoader-$version-$rid"
out="$repo/artifacts/$name/MintHeimLoader"
zip_file="$repo/artifacts/$name.zip"

rm -rf "$repo/artifacts/$name" "$zip_file"
echo "Publishing $name ..."
dotnet publish "$repo/src/MintHeimLoader.App" -c Release -r "$rid" --self-contained true \
    -p:Version="$version" -p:DebugType=None -p:DebugSymbols=false -o "$out" --nologo -v quiet

# A build must never carry a developer's own logs, launch history, hang reports or settings.
stray="$(find "$out" \( -iname '*.log' -o -iname 'LogOutput*' -o -iname 'launch-history.json' -o -iname 'hang-*.txt' -o -iname 'settings.json' \) | head -5)"
if [ -n "$stray" ]; then
    echo "Refusing to package: found files that belong to a user's data, not the app:" >&2
    echo "$stray" >&2
    exit 1
fi

[ -f "$out/MintHeimLoader.App.exe" ] || { echo "The publish did not produce MintHeimLoader.App.exe." >&2; exit 1; }
mv "$out/MintHeimLoader.App.exe" "$out/MintHeimLoader.exe"

# The marker file is what turns portable mode on (see AppPaths).
cat > "$out/portable.txt" <<'TXT'
This file makes MintHeimLoader portable: your profiles, downloaded mods and settings are kept in the
"data" folder next to the program. Delete this file to use %LOCALAPPDATA%\MintHeimLoader instead.
TXT

cat > "$out/README.txt" <<'TXT'
MintHeimLoader for Windows (portable)

1. Unzip this folder anywhere you like (not inside Program Files).
2. Run MintHeimLoader.exe.
3. If Windows SmartScreen says the app is unrecognised, choose "More info" and then "Run anyway".
   The app is not code-signed.

Close Valheim before you switch profiles. Profiles, downloads and settings live in the "data" folder here, so
copying or deleting this folder moves or removes them too.

https://github.com/Jashcraft/MintHeimLoader
TXT

( cd "$repo/artifacts/$name" && zip -qr "$zip_file" MintHeimLoader )
echo "Done:"
du -sh "$out" "$zip_file"
