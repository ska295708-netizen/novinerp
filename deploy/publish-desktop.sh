#!/usr/bin/env bash
# ساخت نسخه‌های قابل حمل (Self-contained، تک‌فایلی) برنامه دسکتاپ برای ویندوز، لینوکس و مک
# استفاده: ./deploy/publish-desktop.sh [win-x64 linux-x64 osx-arm64 ...]
set -euo pipefail
cd "$(dirname "$0")/.."
if [ $# -gt 0 ]; then RIDS=("$@"); else RIDS=(win-x64 linux-x64 osx-arm64); fi
for rid in "${RIDS[@]}"; do
  echo "==> $rid"
  dotnet publish src/Clients/NovinERP.Desktop -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
    -o "publish/desktop/$rid"
done
echo "خروجی‌ها در پوشه publish/desktop"
