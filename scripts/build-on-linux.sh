#!/usr/bin/env bash
# Builds the ARM version of kritzel on a Linux server, to try it out and to keep the
# large files off a small disk. Releases come from Build-Release.ps1 on Windows.
#
# Needs dotnet-sdk-10.0, unzip and curl. Puts the installer into <packages>/<version>-<commit>.
set -euo pipefail
cd "$(dirname "$0")/.."
packages=${1:?Usage: build-on-linux.sh <folder for the packages>}
version=$(tr -d '\r\n' < VERSION)
target="$packages/$version-$(git rev-parse --short HEAD)"
publish=artifacts/publish-win-arm64
# Everything about the NPU's libraries is read from the release script, which decides on them.
release=scripts/Build-Release.ps1
arm() { sed -n "/^    'win-arm64' = @{/,/^    }/p" "$release"; }
url=$(arm | sed -n "s/.*Url *= '\(.*\)'.*/\1/p")
sum=$(arm | sed -n "s/.*Sha256 *= '\(.*\)'.*/\1/p")
mapfile -t libraries < <(arm | sed -n '/Libraries/,/ForEach/p' | grep -o "'[^']*'" | tr -d "'")

# Keep dotnet's background build servers off: over SSH a lingering VBCSCompiler or MSBuild node
# inherits stdout/stderr and keeps the session open until its idle timeout after the build finishes.
export MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_USE_MSBUILD_SERVER=0

rm -rf ./artifacts/publish-win-arm64
dotnet publish src/Kritzel.App --configuration Release --runtime win-arm64 --self-contained --output "$publish" \
    -p:VoicesRequired=true -p:UseSharedCompilation=false --disable-build-servers

mkdir -p .tools "$publish/hexagon" "$publish/Licenses/Qualcomm"
package=.tools/onnxruntime-qnn.zip
[ -f "$package" ] || curl -sSfL -o "$package" "$url"
echo "$sum  $package" | sha256sum --check --quiet
unzip -q -o -j "$package" "${libraries[@]/#/runtimes/win-arm64/native/}" -d "$publish/hexagon"
unzip -q -o -j "$package" '*LICENSE*' ThirdPartyNotices.txt -d "$publish/Licenses/Qualcomm"

[ -x .tools/vpk ] || dotnet tool install vpk --version 1.2.0 --tool-path .tools
mkdir -p "$target"
.tools/vpk '[win]' pack --packId kritzel --packVersion "$version" --packDir "$publish" --mainExe kritzel.exe \
    --packTitle kritzel --packAuthors kritzel --icon src/Kritzel.App/Assets/kritzel.ico \
    --runtime win-arm64 --channel win-arm64 --noPortable --outputDir "$target"
(cd "$target" && sha256sum -- *.nupkg *.exe > SHA256SUMS)
ls -l "$target"
