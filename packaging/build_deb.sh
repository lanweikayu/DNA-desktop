#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SRC_APP="${ROOT_DIR}/src/DnaLinuxDesktop"
STAGE_DIR="/tmp/dna_deb_stage"
DEB_OUT="${ROOT_DIR}/DNA-linux-desktop-install.deb"

echo ">>> [1/5] Publishing self-contained Avalonia app (linux-x64)..."
dotnet publish "${SRC_APP}/DnaLinuxDesktop.csproj" \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:PublishSingleFile=false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "${ROOT_DIR}/src/DnaLinuxDesktop/bin/publish-linux-x64"

echo ">>> [2/5] Preparing Debian package staging tree (/usr/local/DNA)..."
rm -rf "${STAGE_DIR}"
mkdir -p "${STAGE_DIR}/DEBIAN"
mkdir -p "${STAGE_DIR}/usr/local/DNA/engine"
mkdir -p "${STAGE_DIR}/usr/local/DNA/mcp"
mkdir -p "${STAGE_DIR}/usr/local/DNA/tools"
mkdir -p "${STAGE_DIR}/usr/local/bin"
mkdir -p "${STAGE_DIR}/usr/share/applications"
mkdir -p "${STAGE_DIR}/usr/share/pixmaps"

# Copy published Avalonia runtime & binary
cp -a "${ROOT_DIR}/src/DnaLinuxDesktop/bin/publish-linux-x64/." "${STAGE_DIR}/usr/local/DNA/"
chmod 755 "${STAGE_DIR}/usr/local/DNA/DNA-linux-desktop"

# Copy Python core engine (clean, without __pycache__)
find "${ROOT_DIR}/src/engine" -maxdepth 1 -name "*.py" -exec cp -a {} "${STAGE_DIR}/usr/local/DNA/engine/" \;
chmod 755 "${STAGE_DIR}/usr/local/DNA/engine/dna_cli.py"

# Copy MCP stdio server & installer helper
find "${ROOT_DIR}/src/mcp" -maxdepth 1 -name "*.py" -exec cp -a {} "${STAGE_DIR}/usr/local/DNA/mcp/" \;
chmod 755 "${STAGE_DIR}/usr/local/DNA/mcp/"*.py

# Copy x86_64 native Android image toolchain
cp -a "${ROOT_DIR}/src/tools/." "${STAGE_DIR}/usr/local/DNA/tools/"
chmod 755 "${STAGE_DIR}/usr/local/DNA/tools/"*

# Copy icon
cp -a "${SRC_APP}/Assets/dna-logo.svg" "${STAGE_DIR}/usr/local/DNA/dna-logo.svg"
install -Dm644 "${SRC_APP}/Assets/dna-logo.svg" "${STAGE_DIR}/usr/share/icons/hicolor/scalable/apps/dna-linux-desktop.svg"
install -Dm644 "${SRC_APP}/Assets/dna-logo.png" "${STAGE_DIR}/usr/share/icons/hicolor/256x256/apps/dna-linux-desktop.png"
install -m644 "${SRC_APP}/Assets/dna-logo.png" "${STAGE_DIR}/usr/share/pixmaps/dna-linux-desktop.png"

echo ">>> [3/5] Writing launcher /usr/local/bin/DNA, /usr/local/bin/dna-mcp & desktop entry..."
cat > "${STAGE_DIR}/usr/local/bin/DNA" << 'EOF'
#!/usr/bin/env bash
export DNA_TOOLS_DIR="/usr/local/DNA/tools"
export PATH="/usr/local/DNA/tools:$PATH"
exec /usr/local/DNA/DNA-linux-desktop "$@"
EOF
chmod 755 "${STAGE_DIR}/usr/local/bin/DNA"

cat > "${STAGE_DIR}/usr/local/bin/dna-mcp" << 'EOF'
#!/usr/bin/env bash
export DNA_ENGINE="/usr/local/DNA/engine/dna_cli.py"
export DNA_TOOLS_DIR="/usr/local/DNA/tools"
export PATH="/usr/local/DNA/tools:$PATH"
exec python3 -u /usr/local/DNA/mcp/dna_mcp_server.py "$@"
EOF
chmod 755 "${STAGE_DIR}/usr/local/bin/dna-mcp"

cat > "${STAGE_DIR}/usr/share/applications/dna-linux-desktop.desktop" << 'EOF'
[Desktop Entry]
Name=DNA-linux-desktop
Comment=Android ROM Unpack & Repack Linux Desktop Workbench
Exec=/usr/local/bin/DNA
Icon=dna-linux-desktop
Terminal=false
Type=Application
Categories=Development;Utility;
EOF
chmod 644 "${STAGE_DIR}/usr/share/applications/dna-linux-desktop.desktop"

echo ">>> [4/5] Writing DEBIAN control & maintainer scripts..."
INSTALLED_KB=$(du -sk "${STAGE_DIR}/usr" | awk '{print $1}')

cat > "${STAGE_DIR}/DEBIAN/control" << EOF
Package: dna-linux-desktop
Version: 1.0.0
Section: devel
Priority: optional
Architecture: amd64
Installed-Size: ${INSTALLED_KB}
Maintainer: DNA-linux-desktop Maintainer <dev@dna-linux.local>
Depends: python3, python3-protobuf, python3-httpx, python3-zstd, e2fsprogs, android-sdk-libsparse-utils, libfontconfig1, libice6, libsm6, libx11-6, libxcursor1, libxext6, libxi6, libxrandr2, libgl1
Recommends: fonts-wqy-microhei | fonts-noto-cjk
Description: DNA-linux-desktop Android ROM Unpack and Repack GUI
 A Linux desktop GUI built with Avalonia UI for unpacking, repacking,
 and converting Android ROM images (EXT4, EROFS, F2FS, Super raw/sparse,
 payload.bin local/cloud, BR, DAT, ZSTD, Sparse chunks, Kernel/Boot)
 with full fs_config and file_contexts permission extraction and plugin support.
EOF

cat > "${STAGE_DIR}/DEBIAN/postinst" << 'EOF'
#!/usr/bin/env bash
set -e
chmod 755 /usr/local/bin/DNA /usr/local/bin/dna-mcp /usr/local/DNA/DNA-linux-desktop /usr/local/DNA/engine/dna_cli.py /usr/local/DNA/mcp/*.py
chmod 755 /usr/local/DNA/tools/*
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database /usr/share/applications >/dev/null 2>&1 || true
fi
exit 0
EOF
chmod 755 "${STAGE_DIR}/DEBIAN/postinst"

echo ">>> [5/5] Building ${DEB_OUT}..."
rm -f "${DEB_OUT}"
dpkg-deb --build --root-owner-group "${STAGE_DIR}" "${DEB_OUT}"
ls -lh "${DEB_OUT}"
dpkg-deb --info "${DEB_OUT}"
rm -rf "${STAGE_DIR}"
echo ">>> Build completed successfully: ${DEB_OUT}"
