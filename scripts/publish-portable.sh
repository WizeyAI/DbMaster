#!/usr/bin/env bash
# Cross-builds the portable Windows release from Linux/macOS: artifacts/DbMaster-win-x64/DbMaster.exe (+ zip).
set -euo pipefail
RUNTIME="${1:-win-x64}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/artifacts/DbMaster-$RUNTIME"
rm -rf "$OUT" "$OUT.zip"
dotnet publish "$ROOT/src/DbMaster.Wpf/DbMaster.Wpf.csproj" -c Release -r "$RUNTIME" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -o "$OUT"
mkdir -p "$OUT/DbMaster.Data" && touch "$OUT/DbMaster.Data/.portable"
(cd "$OUT" && (command -v zip >/dev/null && zip -qr "$OUT.zip" . || python3 -c "import shutil,sys; shutil.make_archive(sys.argv[1], 'zip', sys.argv[2])" "$OUT" "$OUT"))
echo "Portable build: $OUT"
ls -la "$OUT"
