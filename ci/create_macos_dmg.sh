#!/bin/bash
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
source ./packaging/vars
version="${VERSION:-0.0.0}"

for architecture in x64 arm64; do
    publish="${PUBLISH_DIR:-./build/publish}/osx-$architecture"
    output="${OUTPUT_DIR:-./build/packages}/MacOS_${architecture}.dmg"
    staging="$(mktemp -d)"
    trap 'rm -rf -- "$staging"' EXIT
    bundle="$staging/$NAME.app"

    mkdir -p "$bundle/Contents/MacOS"
    cp packaging/macos/Info.plist "$bundle/Contents/Info.plist"
    /usr/libexec/PlistBuddy -c "Add :CFBundleShortVersionString string ${version%%-*}" "$bundle/Contents/Info.plist"
    /usr/libexec/PlistBuddy -c "Add :CFBundleVersion string ${GITHUB_RUN_NUMBER:-1}" "$bundle/Contents/Info.plist"
    cp -p "$publish/$NAME" "$bundle/Contents/MacOS/"
    if [ -f "$publish/libinnowrap.dylib" ]; then
        cp -p "$publish/libinnowrap.dylib" "$bundle/Contents/MacOS/"
    fi
    codesign --force --sign - "$bundle"
    hdiutil create -srcfolder "$staging" -volname KnossosNET -format UDZO "$output"

    rm -rf -- "$staging"
    trap - EXIT
done
