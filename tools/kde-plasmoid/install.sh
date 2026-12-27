#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BUILD_DIR="${SCRIPT_DIR}/build"
STAGE_DIR="${BUILD_DIR}/stage"
PLUGIN_SUBDIR="${STAGE_DIR}/contents/ui/HyPlayerWidget"
APPLET_ID="org.shirasagi.hyplayer.widget"

cmake -S "${SCRIPT_DIR}" -B "${BUILD_DIR}" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "${BUILD_DIR}"

rm -rf "${STAGE_DIR}"
mkdir -p "${PLUGIN_SUBDIR}"
cp -a "${SCRIPT_DIR}/package/." "${STAGE_DIR}/"
cp "${BUILD_DIR}/boundless_fade.frag.qsb" "${STAGE_DIR}/contents/ui/"
cp "${BUILD_DIR}/libhyplayerwidgetplugin.so" "${PLUGIN_SUBDIR}/"
cp "${SCRIPT_DIR}/plugin/qmldir" "${PLUGIN_SUBDIR}/"

if kpackagetool6 -t Plasma/Applet --show "${APPLET_ID}" >/dev/null 2>&1; then
    kpackagetool6 -t Plasma/Applet --upgrade "${STAGE_DIR}"
else
    kpackagetool6 -t Plasma/Applet --install "${STAGE_DIR}"
fi

echo "Installed Plasma 6 widget '${APPLET_ID}'."
echo "Preview standalone: plasmoidviewer -a ${APPLET_ID}"
