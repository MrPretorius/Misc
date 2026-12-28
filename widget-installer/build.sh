#!/bin/bash
# Builds WidgetSetup.exe on Linux from the widgets' sources, without a Windows PC.
# Needs: dotnet-sdk-8.0, wine, curl, unzip. Usage: build.sh [folder for the result]
# The two tools come from nuget.org at a fixed version, checked against the checksums below.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
repo=$(dirname "$here")
out=$(mkdir -p "${1:-$here/out}" && cd "${1:-$here/out}" && pwd)
work=${WORK:-$HOME/.cache/widget-installer}
mkdir -p "$work/programs"

fetch() {     # id, version, checksum
  if [ ! -d "$work/$1" ]; then
    curl -fsSL -o "$work/$1.zip" "https://api.nuget.org/v3-flatcontainer/$1/$2/$1.$2.nupkg"
    echo "$3  $work/$1.zip" | sha256sum -c --quiet
    unzip -q "$work/$1.zip" -d "$work/$1"
  fi
}
fetch tools.innosetup 7.1.1 116cc1548c861f2f9bb9aef9b3017ed834e49804b6435853a8b6ba2e8f76ba67
fetch microsoft.netframework.referenceassemblies.net48 1.0.3 8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2

framework=$work/microsoft.netframework.referenceassemblies.net48/build/.NETFramework/v4.8
compiler=$(ls -d "$(dirname "$(readlink -f "$(command -v dotnet)")")"/sdk/*/Roslyn/bincore/csc.dll | tail -1)

build() {     # source, without .cs
  local name=$(basename "$1") references=()
  for r in mscorlib System System.Core System.Xml PresentationCore PresentationFramework WindowsBase System.Xaml System.Web.Extensions; do
    references+=("/r:$framework/$r.dll")
  done
  # C# 5, as in Windows' own compiler, which builds the updates.
  dotnet "$compiler" /nologo /noconfig /nostdlib+ /langversion:5 /target:winexe /optimize+ /deterministic+ \
    "/pathmap:$repo=/src" "${references[@]}" "/out:$work/programs/$name.exe" "$repo/$1.cs"
}
build widget-manager/WidgetManager &
build analog-performance-widget/AnalogPerformance &
build analog-usage-widget/AnalogUsage &
build desktop-shimeji/DesktopShimeji &
for job in $(jobs -p); do wait "$job"; done

windows() { echo "Z:${1//\//\\}"; }
wine "$work/tools.innosetup/tools/ISCC.exe" /Qp "/DVersion=${VERSION:-$(date +%Y.%-m.%-d)}" \
  "/DRepo=$(windows "$repo")" "/DPrograms=$(windows "$work/programs")" "/O$(windows "$out")" "$(windows "$here/WidgetSetup.iss")"
sha256sum "$out/WidgetSetup.exe"
