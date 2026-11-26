#!/usr/bin/env bash
# Builds a .deb for Debian-family systems (Linux Mint, Ubuntu, Debian): MintHeimLoader goes in /opt, with a
# "mintheimloader" command, a menu entry and icons. The .NET runtime is bundled, so nothing else needs installing.
# Output: artifacts/mintheimloader_<version>_<arch>.deb
# Usage:  packaging/build-deb.sh [version] [rid]     (defaults: 1.0.0, linux-x64)
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:-1.0.0}"
rid="${2:-linux-x64}"
case "$rid" in
    linux-x64)   arch=amd64 ;;
    linux-arm64) arch=arm64 ;;
    *) echo "Unsupported runtime '$rid' (use linux-x64 or linux-arm64)." >&2; exit 1 ;;
esac

pkg="mintheimloader"
work="$repo/artifacts/deb/${pkg}_${version}_${arch}"
out="$repo/artifacts/${pkg}_${version}_${arch}.deb"
author="$(git -C "$repo" config user.name || echo MintHeimLoader)"
maintainer="$author <$(git -C "$repo" config user.email || echo noreply@invalid)>"

rm -rf "$work" "$out"
mkdir -p "$work/DEBIAN" "$work/opt/$pkg" "$work/usr/bin" "$work/usr/share/applications" "$work/usr/share/doc/$pkg"

echo "Publishing $rid (self-contained) ..."
dotnet publish "$repo/src/MintHeimLoader.App" -c Release -r "$rid" --self-contained true \
    -p:Version="$version" -o "$work/opt/$pkg" --nologo -v quiet
# No portable.txt here: an installed copy keeps each user's data in their own home folder.
rm -f "$work/opt/$pkg/portable.txt"

ln -s "/opt/$pkg/MintHeimLoader.App" "$work/usr/bin/$pkg"

# Menu entry (Exec is the command on the PATH) and icons.
sed -e "s|@EXEC@|$pkg|" -e "s|@WMCLASS@|MintHeimLoader.App|" \
    "$repo/packaging/mintheimloader.desktop" > "$work/usr/share/applications/$pkg.desktop"
mkdir -p "$work/usr/share/icons"
cp -r "$repo/packaging/icons/hicolor" "$work/usr/share/icons/hicolor"

# Documentation Debian expects: a changelog and the license terms.
{
    echo "$pkg ($version) unstable; urgency=medium"
    echo
    echo "  * Release $version."
    echo
    echo " -- $maintainer  $(date -R)"
} | gzip -9n > "$work/usr/share/doc/$pkg/changelog.gz"
cat > "$work/usr/share/doc/$pkg/copyright" <<TXT
Copyright (C) $(date +%Y) $author

MintHeimLoader is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version.

On Debian systems, the full text of the GNU General Public License version 3 is in
/usr/share/common-licenses/GPL-3.
TXT


# A build must never carry a developer's own logs, launch history, hang reports or settings.
stray="$(find "$work" \( -iname '*.log' -o -iname 'LogOutput*' -o -iname 'launch-history.json' -o -iname 'hang-*.txt' -o -iname 'settings.json' \) -not -path '*/usr/share/doc/*' | head -5)"
if [ -n "$stray" ]; then
    echo "Refusing to package: found files that belong to a user's data, not the app:" >&2
    echo "$stray" >&2
    exit 1
fi

# Sensible permissions: root-owned, readable by everyone, writable by no one but root.
find "$work" -type d -exec chmod 755 {} +
find "$work" -type f -exec chmod 644 {} +
chmod 755 "$work/opt/$pkg/MintHeimLoader.App" "$work/opt/$pkg/createdump" 2>/dev/null || true

cat > "$work/DEBIAN/control" <<CONTROL
Package: $pkg
Version: $version
Section: utils
Priority: optional
Architecture: $arch
Maintainer: $maintainer
Installed-Size: $(du -sk "$work/opt" "$work/usr" | awk '{s+=$1} END {print s}')
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3t64 | libssl3, libicu76 | libicu74 | libicu72 | libicu70 | libicu67, libfontconfig1, libx11-6, libice6, libsm6, libxext6, libxi6, libxcursor1, libxrandr2
Description: Mod manager for Valheim
 MintHeimLoader manages Valheim mods through Thunderstore. It has profiles that
 can be switched in one click, load order, dependency resolution, update checks,
 profile export and import, and a Setup tab that checks that BepInEx really
 loaded.
 .
 Your profiles and downloads are kept in ~/.local/share/MintHeimLoader.
CONTROL

dpkg-deb --root-owner-group -Zxz --build "$work" "$out" >/dev/null
echo "Built $out"
ls -lh "$out" | awk '{print "Size: " $5}'
