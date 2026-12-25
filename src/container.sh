#!/bin/bash
# Runs as root inside the container. Modes:
#   base FOLDER...   prepare the container (safe to repeat)
#   install FILE     install a .deb and print its launchers
#   remove PACKAGE   uninstall a package
# Lines starting with "@" are read by the Windows side; everything else is log text.
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive LC_ALL=C.UTF-8
mode="$1"; shift
apps=/var/lib/debrunner

b64() { base64 -w0; }

# Finish anything a previous run left half done, for example because the window was closed.
dpkg --configure -a

if [ "$mode" = base ]; then
    apt-get update -q
    apt-get install -y -q --no-install-recommends \
        libgl1 libgl1-mesa-dri libglx-mesa0 libegl1 libegl-mesa0 libwayland-cursor0 \
        fontconfig shared-mime-info hicolor-icon-theme locales ca-certificates dbus-daemon
    locale-gen ar_EG.UTF-8 en_US.UTF-8
    id app >/dev/null 2>&1 || useradd -m -s /bin/bash app
    printf '[user]\ndefault=app\n[interop]\nappendWindowsPath=false\n' > /etc/wsl.conf
    {
        echo '<?xml version="1.0"?><!DOCTYPE fontconfig SYSTEM "fonts.dtd"><fontconfig>'
        echo '<dir>/mnt/c/Windows/Fonts</dir>'
        for d in /mnt/c/Users/*/AppData/Local/Microsoft/Windows/Fonts; do
            if [ -d "$d" ]; then echo "<dir>$d</dir>"; fi
        done
        echo '</fontconfig>'
    } > /etc/fonts/local.conf
    # Each argument is "LinkName=C:\Windows\Folder".
    for pair in "$@"; do
        link="/home/app/${pair%%=*}"; target="$(wslpath -u "${pair#*=}")" || continue
        if [ -d "$target" ] && [ ! -e "$link" ]; then ln -s "$target" "$link"; fi
    done
    mkdir -p "$apps"; apt-get clean
    touch "$apps/ready"
    exit 0
fi

if [ "$mode" = remove ]; then
    pkg="$1"
    apt-get purge -y -q "$pkg"
    apt-get autoremove -y -q --purge
    if [ -f "$apps/$pkg--icons" ]; then xargs -r -d '\n' rm -f < "$apps/$pkg--icons"; fi
    rm -f "$apps/$pkg"--*
    exit 0
fi

# ---------- install ----------
deb="$1"
pkg="$(dpkg-deb -f "$deb" Package)" || { echo "@ERROR badfile"; exit 3; }
arch="$(dpkg-deb -f "$deb" Architecture)"
case "$arch" in amd64|all) ;; *) echo "@ERROR arch $arch"; exit 4 ;; esac

apt-get update -q
apt-get install -y -q --no-install-recommends --allow-downgrades --reinstall "$deb"
apt-get clean
rm -f "$apps/$pkg"--*.sh
echo "@PACKAGE $pkg"

field() { awk -F= -v k="$2" '/^\[/{on=($0 ~ /^\[Desktop Entry\]/)} on && $1==k {sub(/^[^=]*=/,""); sub(/\r$/,""); print; exit}' "$1"; }

# Prints the best icon as base64 PNG, or nothing.
icon() {
    local name="$1" png="" svg="" list
    [ -n "$name" ] || return 0
    case "$name" in
        /*) list="$name" ;;
        *)  name="${name%.png}"; name="${name%.svg}"
            list="$(find /usr/share/icons /usr/share/pixmaps /usr/local/share/icons \( -name "$name.png" -o -name "$name.svg" \) 2>/dev/null || true)" ;;
    esac
    png="$(grep '\.png$' <<< "$list" | while read -r f; do [ -f "$f" ] && stat -L -c '%s %n' "$f"; done | sort -rn | head -1 | cut -d' ' -f2- || true)"
    svg="$(grep '\.svg$' <<< "$list" | grep -v symbolic | head -1 || true)"
    if [ -n "$svg" ] && [ -f "$svg" ] && { [ -z "$png" ] || [ "$(stat -L -c %s "$png")" -lt 3000 ]; }; then
        command -v rsvg-convert >/dev/null || apt-get install -y -q --no-install-recommends librsvg2-bin >&2 || true
        rsvg-convert -w 256 -h 256 -a "$svg" 2>/dev/null | b64 && return 0
    fi
    if [ -n "$png" ] && [ "$(stat -L -c %s "$png")" -lt 3000000 ]; then b64 < "$png"; fi
}

n=0
while read -r f; do
    [ -f "$f" ] || continue
    [ "$(field "$f" NoDisplay)" = true ] && continue
    [ "$(field "$f" Hidden)" = true ] && continue
    run="$(field "$f" Exec | sed -E 's/%%/\x01/g; s/ *"?%[a-zA-Z]"?//g; s/\x01/%/g')"
    [ -n "$run" ] || continue
    term=0; [ "$(field "$f" Terminal)" = true ] && term=1
    n=$((n + 1)); [ $n -le 5 ] || break
    script="$apps/$pkg--$n.sh"
    if [ $term = 1 ]; then printf '#!/bin/bash\nexec %s\n' "$run" > "$script"
    else printf '#!/bin/bash\nmkdir -p ~/.cache\nexec dbus-run-session -- %s > ~/.cache/%s.log 2>&1\n' "$run" "$pkg-$n" > "$script"; fi
    chmod 755 "$script"
    name="$(field "$f" Icon)"; png="$(icon "$name")"
    # WSLg doesn't look in the 256x256 folder, and shows a penguin when it finds nothing.
    case "$name" in ""|*/*) ;; *)
        copy="/usr/share/pixmaps/${name%.png}.png"
        if [ -n "$png" ] && [ ! -e "$copy" ]; then mkdir -p /usr/share/pixmaps; base64 -d <<< "$png" > "$copy"; echo "$copy" >> "$apps/$pkg--icons"; fi ;;
    esac
    echo "@APP $script $term $(field "$f" Name | b64) $png"
done < <(dpkg -L "$pkg" | grep -E '^/usr/(local/)?share/applications/.*\.desktop$' || true)

if [ $n = 0 ]; then
    cmds="$(dpkg -L "$pkg" | grep -E '^/usr/(local/)?(s?bin|games)/[^/]+$' | xargs -r -n1 basename | head -20 | tr '\n' ' ' || true)"
    if [ -n "$cmds" ]; then
        script="$apps/$pkg--1.sh"
        printf '#!/bin/bash\necho %q\nexec bash\n' "Commands: $cmds" > "$script"; chmod 755 "$script"
        echo "@APP $script 1 $(printf %s "$pkg" | b64) "
    fi
    echo "@NOGUI $cmds"
fi
