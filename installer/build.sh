#!/usr/bin/env bash
# Builds artifacts/NEXUS-Browser-Setup-<version>.exe. Works in Git Bash on Windows and on Linux.
# Needs the .NET 10 SDK, NSIS 3 and Python 3. SKIP_PUBLISH=1 packs artifacts/app as it is.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)}
if [ "${SKIP_PUBLISH:-}" != 1 ]; then
  rm -rf artifacts/app
  dotnet publish src/Nexus.Browser -c Release -o artifacts/app -p:Version="$version"
fi
cp src/Nexus.Browser/Assets/nexus.png artifacts/app/
# Microsoft's small WebView2 downloader. Without it the installer cannot add a missing runtime.
setup=artifacts/MicrosoftEdgeWebview2Setup.exe
[ -s "$setup" ] || curl -fsSL -o "$setup" 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' || rm -f "$setup"
if [ -s "$setup" ]; then cp "$setup" artifacts/app/; else echo "WARNING: WebView2 bootstrapper is not included" >&2; fi
python3 -I installer/make_file_list.py artifacts/app installer/files.nsh
makensis -V2 -INPUTCHARSET UTF8 -DVERSION="$version" -DOUTFILE="../artifacts/NEXUS-Browser-Setup-$version.exe" installer/nexus.nsi
ls -l "artifacts/NEXUS-Browser-Setup-$version.exe"
