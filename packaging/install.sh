#!/usr/bin/env bash
# Builds MintHeimLoader and adds it to your application menu with its icon, for the current user only
# (nothing outside your home folder is touched). Run it again after pulling changes to update the app.
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
app_dir="$HOME/.local/opt/MintHeimLoader"
exe="$app_dir/MintHeimLoader.App"

echo "Building into $app_dir ..."
dotnet publish "$repo/src/MintHeimLoader.App" -c Release -o "$app_dir" --nologo -v quiet

echo "Installing icons ..."
for dir in "$repo"/packaging/icons/hicolor/*/apps; do
    size="$(basename "$(dirname "$dir")")"
    mkdir -p "$data/icons/hicolor/$size/apps"
    cp "$dir/mintheimloader.png" "$data/icons/hicolor/$size/apps/mintheimloader.png"
done
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -f -t "$data/icons/hicolor" || true

echo "Adding the menu entry ..."
mkdir -p "$data/applications"
sed -e "s|@EXEC@|$exe|" -e "s|@WMCLASS@|MintHeimLoader.App|" \
    "$repo/packaging/mintheimloader.desktop" > "$data/applications/mintheimloader.desktop"
command -v update-desktop-database >/dev/null && update-desktop-database "$data/applications" || true

echo "Done. Search for MintHeimLoader in your menu; right-click it there to pin it to the taskbar."
