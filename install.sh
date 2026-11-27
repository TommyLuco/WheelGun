#!/usr/bin/env bash
# Installs Wheelgun (the Linux port of CrewChiefV4) for the current user:
# the app itself, its icons, a desktop entry and a `wheelgun` command.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
prefix="${PREFIX:-$HOME/.local}"
uninstall=false
sizes="16 24 32 48 64 128 256 512"

usage() {
  cat <<'EOF'
Usage: ./install.sh [options]

  --prefix DIR   install under DIR (default: ~/.local, so ~/.local/bin/wheelgun)
  --uninstall    remove the app, icons, desktop entry and launcher
  -h, --help     show this help

The first run publishes the Avalonia GUI self-contained (~100 MB) and needs
network access for the .NET runtime pack; later runs reuse the build cache.
Your settings and voice packs in ~/.config/crewchief-linux are never touched.
EOF
}

while [ $# -gt 0 ]; do
  case "$1" in
    --prefix)
      [ $# -ge 2 ] || { echo "--prefix needs a directory" >&2; exit 2; }
      prefix="$2"; shift 2 ;;
    --prefix=*) prefix="${1#*=}"; shift ;;
    --uninstall) uninstall=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
done

# ~/.local follows XDG (a custom XDG_DATA_HOME wins); any other prefix gets its own share dir.
prefix="${prefix%/}"
if [ "$prefix" = "$HOME/.local" ]; then
  data_home="${XDG_DATA_HOME:-$HOME/.local/share}"
else
  data_home="$prefix/share"
fi

appdir="$data_home/wheelgun"
bindir="$prefix/bin"
launcher="$bindir/wheelgun"
desktopdir="$data_home/applications"
desktopfile="$desktopdir/wheelgun.desktop"
icondir="$data_home/icons/hicolor"

refresh_caches() {
  if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$desktopdir" >/dev/null 2>&1 || true
  fi
  if [ -f "$icondir/index.theme" ] && command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t "$icondir" >/dev/null 2>&1 || true
  fi
}

if $uninstall; then
  rm -rf "$appdir"
  rm -f "$launcher" "$desktopfile"
  for size in $sizes; do
    rm -f "$icondir/${size}x${size}/apps/wheelgun.png"
  done
  rm -f "$icondir/scalable/apps/wheelgun.svg"
  refresh_caches
  echo "Wheelgun removed from $prefix."
  echo "Settings and voice packs in ~/.config/crewchief-linux were left in place."
  exit 0
fi

# --- .NET SDK: project-local first, then whatever is on PATH ---------------
dotnet_bin=""
for candidate in "${WHEELGUN_DOTNET:-}" "$here/.dotnet/dotnet" "$(command -v dotnet || true)"; do
  if [ -n "$candidate" ] && [ -x "$candidate" ]; then
    dotnet_bin="$candidate"
    break
  fi
done

if [ -z "$dotnet_bin" ]; then
  cat >&2 <<'EOF'
No .NET SDK found.

Wheelgun builds with the .NET 8 SDK. Either install it system-wide
(Debian/Ubuntu: sudo apt install dotnet-sdk-8.0; Fedora: sudo dnf install dotnet-sdk-8.0)
or put one in the project, where this script looks first:

  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir "$PWD/.dotnet"

Set WHEELGUN_DOTNET=/path/to/dotnet to use a specific SDK.
EOF
  exit 1
fi

if ! "$dotnet_bin" --list-sdks 2>/dev/null | grep -q '^8\.'; then
  echo "warning: $dotnet_bin has no .NET 8 SDK; the build may fail" >&2
fi

export PATH="$(dirname "$dotnet_bin"):$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

staging="$(mktemp -d "${TMPDIR:-/tmp}/wheelgun-install.XXXXXX")"
trap 'rm -rf "$staging"' EXIT

echo "Building Wheelgun…"
"$dotnet_bin" publish "$here/linux/gui/CrewChiefV4.Linux.Gui.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -o "$staging" --nologo -v q

echo "Installing into $appdir"
rm -rf "$appdir"
mkdir -p "$appdir" "$bindir"
cp -a "$staging/." "$appdir/"

# The apphost carries its assembly name, so it runs under the name the desktop
# entry and the window class both expect.
if [ -f "$appdir/CrewChiefV4.Linux.Gui" ]; then
  mv "$appdir/CrewChiefV4.Linux.Gui" "$appdir/wheelgun"
fi
chmod +x "$appdir/wheelgun"
ln -sfn "$appdir/wheelgun" "$launcher"

# The source checkout ships upstream's voice packs; link them so a fresh
# install has an English pack before anything is downloaded.
if [ -d "$here/upstream/CrewChiefV4/sounds" ]; then
  ln -sfn "$here/upstream/CrewChiefV4/sounds" "$appdir/sounds"
fi

for size in $sizes; do
  source="$here/assets/icons/wheelgun-$size.png"
  [ -f "$source" ] || continue
  install -Dm644 "$source" "$icondir/${size}x${size}/apps/wheelgun.png"
done
install -Dm644 "$here/assets/wheelgun.svg" "$icondir/scalable/apps/wheelgun.svg"

mkdir -p "$desktopdir"
sed "s|^Exec=.*|Exec=\"$appdir/wheelgun\"|" \
  "$here/packaging/wheelgun.desktop" > "$desktopfile"
chmod +x "$desktopfile"
refresh_caches

cat <<EOF
Wheelgun is installed.

  app       $appdir
  command   $launcher
  menu      Wheelgun, under Games
  settings  ~/.config/crewchief-linux

Start it with \`wheelgun\` or from your app menu. Remove it with:
  $here/install.sh --uninstall
EOF
