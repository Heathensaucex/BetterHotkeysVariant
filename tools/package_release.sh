#!/usr/bin/env bash
# Builds Better Hotkeys in Release and packs the Nexus Mods zip:
#   mod/BetterHotkeys/release/BetterHotkeys-<version>.zip
#     BepInEx/plugins/BetterHotkeys.dll
#     LICENSE
# Extract it into the game folder (the one holding DawnOfWar4.exe). Only the mod DLL and its license
# go in: never the test plugin, profiles, cards.json or logs.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MOD="$ROOT/mod/BetterHotkeys"
OUT="$MOD/release"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"

# One version everywhere: Plugin.Version (BepInEx, log) and the csproj <Version> (DLL file info).
v_plugin=$(sed -nE 's/.*const string Version = "([^"]+)".*/\1/p' "$MOD/Plugin.cs")
v_proj=$(sed -nE 's:.*<Version>([^<]+)</Version>.*:\1:p' "$MOD/BetterHotkeys.csproj")
if [[ -z "$v_plugin" || "$v_plugin" != "$v_proj" ]]; then
  echo "Version mismatch: Plugin.cs '$v_plugin' vs BetterHotkeys.csproj '$v_proj'" >&2
  exit 1
fi
VERSION="$v_plugin"

if [[ -n "$(git -C "$ROOT" status --porcelain -- mod/BetterHotkeys)" ]]; then
  echo "Warning: mod/BetterHotkeys has uncommitted changes; this zip won't match a commit." >&2
fi

( cd "$MOD" && "$DOTNET" build -c Release -nologo -v q )
DLL="$MOD/bin/Release/net6.0/BetterHotkeys.dll"
[[ -f "$DLL" ]] || { echo "No DLL at $DLL" >&2; exit 1; }

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
mkdir -p "$STAGE/BepInEx/plugins"
cp "$DLL" "$STAGE/BepInEx/plugins/BetterHotkeys.dll"
cp "$ROOT/LICENSE" "$STAGE/LICENSE"

mkdir -p "$OUT"
ZIP="$OUT/BetterHotkeys-$VERSION.zip"
rm -f "$ZIP"
( cd "$STAGE" && TZ=UTC touch -t 202601010000 BepInEx BepInEx/plugins BepInEx/plugins/BetterHotkeys.dll LICENSE \
  && zip -X -q -r "$ZIP" BepInEx LICENSE )

echo "Packed $ZIP"
unzip -l "$ZIP"
echo "sha256 dll: $(sha256sum "$DLL" | cut -c1-64)"
echo "sha256 zip: $(sha256sum "$ZIP" | cut -c1-64)"
