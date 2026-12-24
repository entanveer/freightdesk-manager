#!/bin/bash
# Builds FreightDeskManager-<version>.pkg on a Mac.  Usage: packaging/macos/build.sh <version>
# Unsigned by default (for tests only). For a release set SIGN_APP and SIGN_PKG to the names of the two Developer ID
# certificates, and API_KEY, API_KEY_ID and API_ISSUER for notarization.
set -euo pipefail
umask 022 # everyone on the Mac must be able to read the installed files
version="$1"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Version must look like 2.0.6"; exit 1; }
cd "$(dirname "$0")/../.."
here=packaging/macos
out=artifacts/macos
rm -rf "$out"
mkdir -p "$out"

fill() { sed -e "s/@VERSION@/$version/g" -e "s/@MINOS@/$minos/g" "$1"; }

# Icon in every size macOS asks for.
icons="$out/AppIcon.iconset"
mkdir "$icons"
for size in 16 32 128 256 512; do
  sips -z $size $size src/FreightDesk.Manager.Mac/Assets/icon.png --out "$icons/icon_${size}x${size}.png" >/dev/null
  sips -z $((size * 2)) $((size * 2)) src/FreightDesk.Manager.Mac/Assets/icon.png --out "$icons/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$out/AppIcon.icns"

entitlements="$here/entitlements.plist"
if [ -n "${SIGN_APP:-}" ]; then
  sign=(codesign --force --options runtime --timestamp --sign "$SIGN_APP")
else
  # Same restrictions as a release, so the test build finds problems with them. Without a certificate the parts
  # share no team, which needs one more exception.
  sign=(codesign --force --options runtime --sign -)
  entitlements="$out/test-entitlements.plist"
  cp "$here/entitlements.plist" "$entitlements"
  /usr/libexec/PlistBuddy -c "Add :com.apple.security.cs.disable-library-validation bool true" "$entitlements"
fi

newest=0
for arch in arm64 x64; do
  dotnet publish src/FreightDesk.Manager.Mac/FreightDesk.Manager.Mac.csproj -c Release -r "osx-$arch" --self-contained \
    -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:Version="$version" -o "$out/publish-$arch" --nologo

  root="$out/root-$arch"
  app="$root/Applications/FreightDesk Manager.app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$root/Library/LaunchAgents"
  cp "$out/publish-$arch/FreightDeskManager" "$out/publish-$arch/"*.dylib "$app/Contents/MacOS/"
  cp "$out/AppIcon.icns" "$here/uninstall.sh" "$app/Contents/Resources/"
  cp "$here/"online.freightdesk.manager.*.plist "$root/Library/LaunchAgents/"

  # Every program file must contain this processor's code. The oldest macOS allowed is the newest any file needs.
  want=$([ "$arch" = arm64 ] && echo arm64 || echo x86_64)
  minos=12.0
  for file in "$app/Contents/MacOS/"*; do
    lipo -archs "$file" | grep -qw "$want" || { echo "$file has no $want code"; exit 1; }
    needs=$(vtool -arch "$want" -show-build "$file" | awk '$1 == "minos" || $1 == "version" { print $2; exit }')
    minos=$(printf '%s\n%s\n' "$minos" "$needs" | sort -V | tail -1)
  done
  echo "$arch: needs macOS $minos"
  newest=$(printf '%s\n%s\n' "$newest" "$minos" | sort -V | tail -1)
  fill "$here/Info.plist" > "$app/Contents/Info.plist"
  plutil -lint "$app/Contents/Info.plist" "$root/Library/LaunchAgents/"*.plist

  for file in "$app/Contents/MacOS/"*.dylib; do "${sign[@]}" "$file"; done
  "${sign[@]}" --entitlements "$entitlements" "$app"
  codesign --verify --deep --strict --verbose=2 "$app"

  hidden=$(find "$root" ! -perm -044)
  [ -z "$hidden" ] || { echo "Not readable for other users: $hidden"; exit 1; }

  # Always install to /Applications, even when a copy of the app lies somewhere else.
  pkgbuild --analyze --root "$root" "$out/components-$arch.plist"
  /usr/libexec/PlistBuddy -c "Set :0:BundleIsRelocatable false" -c "Set :0:BundleIsVersionChecked false" "$out/components-$arch.plist"
  chmod +x "$here/scripts/"*
  pkgbuild --root "$root" --component-plist "$out/components-$arch.plist" --scripts "$here/scripts" \
    --identifier "online.freightdesk.manager.$arch" --version "$version" --install-location / "$out/$arch.pkg"
done

minos=$newest
fill "$here/distribution.xml" > "$out/distribution.xml"
pkg="$out/FreightDeskManager-$version.pkg"
productbuild --distribution "$out/distribution.xml" --package-path "$out" ${SIGN_PKG:+--sign "$SIGN_PKG" --timestamp} "$pkg"

if [ -n "${SIGN_PKG:-}" ]; then
  key=(--key "$API_KEY" --key-id "$API_KEY_ID" --issuer "$API_ISSUER")
  xcrun notarytool submit "$pkg" "${key[@]}" --wait --timeout 30m --output-format json | tee "$out/notary.json"
  if [ "$(plutil -extract status raw -o - "$out/notary.json")" != Accepted ]; then
    xcrun notarytool log "$(plutil -extract id raw -o - "$out/notary.json")" "${key[@]}"
    exit 1
  fi
  xcrun stapler staple "$pkg"
  xcrun stapler validate "$pkg"
  spctl --assess --type install -vv "$pkg"
fi
(cd "$out" && shasum -a 256 "$(basename "$pkg")" | tee SHA256SUMS.txt)
