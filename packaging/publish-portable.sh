#!/usr/bin/env bash
# Builds a self-contained, portable copy of MintHeimLoader: the .NET runtime is included, so it runs on a
# machine with nothing installed, and it keeps all its data in a "data" folder next to the program.
# Output: artifacts/MintHeimLoader-<rid>/ and a .tar.gz of it. Usage: packaging/publish-portable.sh [rid]
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
rid="${1:-linux-x64}"
name="MintHeimLoader-$rid"
out="$repo/artifacts/$name"

rm -rf "$out" "$out.tar.gz"
echo "Publishing $name ..."
dotnet publish "$repo/src/MintHeimLoader.App" -c Release -r "$rid" --self-contained true -o "$out" --nologo -v quiet


# A build must never carry a developer's own logs, launch history, hang reports or settings.
stray="$(find "$out" \( -iname '*.log' -o -iname 'LogOutput*' -o -iname 'launch-history.json' -o -iname 'hang-*.txt' -o -iname 'settings.json' \) -not -path '*/usr/share/doc/*' | head -5)"
if [ -n "$stray" ]; then
    echo "Refusing to package: found files that belong to a user's data, not the app:" >&2
    echo "$stray" >&2
    exit 1
fi

# The marker file is what turns portable mode on (see AppPaths).
cat > "$out/portable.txt" <<'TXT'
This file makes MintHeimLoader portable: your profiles, downloaded mods and settings are kept in the
"data" folder next to the program instead of in your home folder. Delete this file to use the normal
location (~/.local/share/MintHeimLoader) instead.
TXT

# tar keeps the executable bit, which zip does not.
tar -C "$repo/artifacts" -czf "$out.tar.gz" "$name"
echo "Done:"
du -sh "$out" "$out.tar.gz"
