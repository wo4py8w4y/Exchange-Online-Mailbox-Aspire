#!/usr/bin/env bash
set -euo pipefail

RID="${1:-win-x64}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_DIR="$REPO_ROOT/dist/$RID"
ZIP_PATH="$REPO_ROOT/dist/MailboxDashboard-$RID.zip"

echo "Publishing MailboxDashboard Standalone for $RID..."
rm -rf "$OUT_DIR" "$ZIP_PATH"
mkdir -p "$OUT_DIR"

dotnet publish "$REPO_ROOT/src/MailboxDashboard.Standalone/MailboxDashboard.Standalone.csproj" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o "$OUT_DIR"

cp "$REPO_ROOT/scripts/HOSTING.md" "$OUT_DIR/HOSTING.md"
if [[ "$RID" == win-* ]]; then
  cp "$REPO_ROOT/scripts/Install-WindowsService.ps1" "$OUT_DIR/Install-WindowsService.ps1"
fi

# Package distributable zip + SHA-256 checksum
python3 - "$OUT_DIR" "$ZIP_PATH" <<'PY'
import hashlib, os, sys, zipfile
src, dst = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
    for root, _, files in os.walk(src):
        for name in sorted(files):
            full = os.path.join(root, name)
            rel = os.path.relpath(full, src)
            zf.write(full, rel)
sha = hashlib.sha256(open(dst, "rb").read()).hexdigest()
with open(dst + ".sha256", "w") as f:
    f.write(f"{sha}  {os.path.basename(dst)}\n")
print(f"Created {dst} ({os.path.getsize(dst) / (1024*1024):.1f} MB)")
print(f"SHA-256: {sha}")
PY
