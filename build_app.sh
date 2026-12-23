#!/bin/bash
set -euo pipefail

APP_NAME="TokenMonitor"
BUILD_DIR=".build/release"
APP_BUNDLE="${APP_NAME}.app"
CONTENTS_DIR="${APP_BUNDLE}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"

echo "Building ${APP_NAME} in release mode..."
CLANG_MODULE_CACHE_PATH=/tmp/clang-module-cache swift build --disable-sandbox -c release

echo "Packaging ${APP_BUNDLE}..."
rm -rf "${APP_BUNDLE}"
mkdir -p "${MACOS_DIR}"

cp "${BUILD_DIR}/${APP_NAME}" "${MACOS_DIR}/${APP_NAME}"

# SwiftPM 资源包（应用原生图标等）
RESOURCE_BUNDLE="${BUILD_DIR}/${APP_NAME}_TokenMonitor.bundle"
if [ -d "${RESOURCE_BUNDLE}" ]; then
    mkdir -p "${CONTENTS_DIR}/Resources"
    rm -rf "${CONTENTS_DIR}/Resources/${APP_NAME}_TokenMonitor.bundle"
    cp -R "${RESOURCE_BUNDLE}" "${CONTENTS_DIR}/Resources/"
fi

cat > "${CONTENTS_DIR}/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key>
    <string>${APP_NAME}</string>
    <key>CFBundleIdentifier</key>
    <string>com.outin.TokenMonitor</string>
    <key>CFBundleName</key>
    <string>${APP_NAME}</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>1.2.6</string>
    <key>CFBundleVersion</key>
    <string>18</string>
    <key>LSMinimumSystemVersion</key>
    <string>13.0</string>
    <key>LSUIElement</key>
    <true/>
</dict>
</plist>
EOF

echo "Ad-hoc signing ${APP_BUNDLE}..."
# swift build 产出的可执行文件只有 linker-signed 签名，没有 bundle 的 _CodeSignature/CodeResources，
# 下载后带 quarantine 标记会被 Gatekeeper 判定为「已损坏」。这里做一次完整的 ad-hoc 签名。
codesign --force --deep --sign - "${APP_BUNDLE}"
codesign --verify --deep --strict "${APP_BUNDLE}"

echo "Done! You can run: open ${APP_BUNDLE}"
