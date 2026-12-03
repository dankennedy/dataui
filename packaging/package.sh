#!/usr/bin/env bash
# Builds the release packages into dist/: a self-contained single-file app per platform, with its
# install script and the install guide. Used by .github/workflows/release.yml; runs locally too.
#   packaging/package.sh 0.1.0
set -euo pipefail

version="${1:?usage: packaging/package.sh <version>}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
out="$root/artifacts/publish"
dist="$root/dist"
rm -rf "$out" "$dist"
mkdir -p "$dist"

publish() {
    dotnet publish "$root/src/DataUi.App" -c Release -r "$1" --self-contained \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
        -p:DebugType=none -p:Version="$version" -o "$out/$1"
}

# The licence, the third-party notices and the bundled font's licence go in every package.
notices() {
    cp "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$1/"
    cp "$root/src/DataUi.App/Assets/Fonts/OFL.txt" "$1/FiraCode-OFL.txt"
}

# Linux: tar keeps the executable bit.
publish linux-x64
stage="$out/package/dataui-$version-linux-x64"
mkdir -p "$stage"
cp "$out/linux-x64/DataUi" "$stage/"
cp "$root/src/DataUi.App/Assets/Icon/dataui.png" "$stage/"
cp "$root/packaging/linux/install.sh" "$stage/"
cp "$root/docs/installing.md" "$stage/INSTALL.md"
notices "$stage"
chmod 755 "$stage/DataUi" "$stage/install.sh"
tar -C "$out/package" -czf "$dist/dataui-$version-linux-x64.tar.gz" "dataui-$version-linux-x64"

# Windows: a zip, made with Python so it works on any build machine.
publish win-x64
stage="$out/package/dataui-$version-win-x64"
mkdir -p "$stage"
cp "$out/win-x64/DataUi.exe" "$stage/"
cp "$root/packaging/windows/install.ps1" "$stage/"
cp "$root/docs/installing.md" "$stage/INSTALL.md"
notices "$stage"
"${PYTHON:-python3}" -c "import shutil, sys; shutil.make_archive(sys.argv[1], 'zip', sys.argv[2], sys.argv[3])" \
    "$dist/dataui-$version-win-x64" "$out/package" "dataui-$version-win-x64"

(cd "$dist" && sha256sum * > SHA256SUMS)
ls -l "$dist"
