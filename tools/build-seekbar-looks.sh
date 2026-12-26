#!/usr/bin/env bash
# シークバーの案ごとのビルドを artifacts/seekbar に作る。使い方: bash tools/build-seekbar-looks.sh
set -e
cd "$(dirname "$0")/.."
for look in Pins Film Wave Chapters Slim; do
    dotnet publish src/StepRecorder.App -c Release -v q -nologo -p:SeekBarLook=$look -p:Version=0.31.8-seekbar-${look,,} -o artifacts/seekbar/$look
done
