#!/usr/bin/env sh
set -e
DIR="$(cd "$(dirname "$0")" && pwd)"
echo "Building native Linux X11/GLX runtime..."
gcc -O3 -march=native "$DIR/omv_linux_runner.c" -o "$DIR/omv_linux_runner" -lX11 -lGL -lm -pthread
chmod +x "$DIR/omv_linux_runner"

# Register .omc double-click launcher (user-local, no root needed!)
mkdir -p "$HOME/.local/share/applications" "$HOME/.local/share/mime/packages"
cat > "$HOME/.local/share/mime/packages/ompivec-omc.xml" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
  <mime-type type="application/x-omc">
    <comment>OMCV Universal Container (Win + Linux)</comment>
    <glob pattern="*.omc"/>
  </mime-type>
</mime-info>
EOF
cat > "$HOME/.local/share/applications/ompivec-omc.desktop" <<EOF
[Desktop Entry]
Name=ompivec (.omc Runner)
Exec="$DIR/omv_linux_runner" %f
Type=Application
MimeType=application/x-omc;
Terminal=false
EOF
command -v update-mime-database >/dev/null && update-mime-database "$HOME/.local/share/mime" || true
command -v update-desktop-database >/dev/null && update-desktop-database "$HOME/.local/share/applications" || true
echo "Done! Now double-click any .omc file or run: ./omv.sh run \"omv_suite (Win+Linux).omc\""
