#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p build
sdk="$(xcrun --sdk macosx --show-sdk-path)"
swiftc -swift-version 5 -parse-as-library -sdk "$sdk" Portal.swift Tests.swift -o build/portal-tests
build/portal-tests
app="build/BJTUAutoLogin.app"
mkdir -p "$app/Contents/MacOS"
for arch in arm64 x86_64; do
  swiftc -swift-version 5 -parse-as-library -O -sdk "$sdk" -target "$arch-apple-macosx13.0" \
    -framework AppKit -framework Security -framework ServiceManagement -framework SystemConfiguration \
    Portal.swift App.swift -o "build/BJTUAutoLogin-$arch"
done
lipo -create build/BJTUAutoLogin-arm64 build/BJTUAutoLogin-x86_64 -output "$app/Contents/MacOS/BJTUAutoLogin"
cp Info.plist "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
lipo -info "$app/Contents/MacOS/BJTUAutoLogin"
ditto -c -k --keepParent "$app" build/BJTUAutoLogin-macOS.zip
