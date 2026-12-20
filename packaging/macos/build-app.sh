#!/usr/bin/env bash
# Builds GordianXI.app from a `dotnet publish` folder and signs it ad hoc (#1404). Runs on macOS only (sips, iconutil,
# codesign). Used by .github/workflows/package-release.yml; on a Mac it can also be run by hand:
#
#   dotnet publish src/Gordian.App/Gordian.App.csproj -c Release -r osx-arm64 --self-contained true \
#     -p:PublishSingleFile=true -p:DebugType=embedded -p:Version=0.1.0 -o publish
#   bash packaging/macos/build-app.sh publish 0.1.0 dist
set -euo pipefail

if [ $# -ne 3 ]; then
  echo "usage: build-app.sh <publish folder> <version> <output folder>" >&2
  exit 2
fi
publish=$1
version=$2
out=$3
here=$(cd "$(dirname "$0")" && pwd)
app="$out/GordianXI.app"

if [ -e "$app" ]; then
  echo "$app already exists" >&2
  exit 1
fi
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# The executable and its native libraries side by side: the OpenAL and ImGui loaders look next to the executable. Nothing
# else may go in Contents/MacOS, where codesign wants every file to be signed code. That leaves out MoltenVK_icd.json, which only
# a separate Vulkan loader reads; NeoVeldrid loads libMoltenVK.dylib by name.
cp "$publish/GordianXI" "$publish"/*.dylib "$app/Contents/MacOS/"
chmod 755 "$app/Contents/MacOS/GordianXI"

cp "$here/Info.plist" "$app/Contents/Info.plist"
numeric=${version%%[-+]*}
plutil -replace CFBundleShortVersionString -string "$numeric" "$app/Contents/Info.plist"
plutil -replace CFBundleVersion -string "$numeric" "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"

# In Resources, and before signing: the signature covers them (#1451).
cp "$here/../../LICENSE" "$here/../../THIRD_PARTY_NOTICES.md" "$app/Contents/Resources/"

iconset=$(mktemp -d)/GordianXI.iconset
mkdir "$iconset"
for size in 16 32 128 256 512; do
  sips -z $size $size "$here/../../src/Gordian.App/Assets/gordian.png" --out "$iconset/icon_${size}x${size}.png" > /dev/null
  sips -z $((size * 2)) $((size * 2)) "$here/../../src/Gordian.App/Assets/gordian.png" --out "$iconset/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/GordianXI.icns"

# Ad hoc ("-"): Apple silicon runs no unsigned code. Not a Developer ID, so Gatekeeper still warns. Inner code first.
xattr -cr "$app"
codesign --force --sign - --timestamp=none "$app"/Contents/MacOS/*.dylib
codesign --force --sign - --timestamp=none "$app"
codesign --verify --deep --strict --verbose=2 "$app"
