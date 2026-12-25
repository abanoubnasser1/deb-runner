#!/bin/bash
# Runs as root inside the container. Modes:
#   base FOLDER...   prepare the container (safe to repeat)
#   install FILE     install a .deb and print its launchers
#   remove PACKAGE   uninstall a package
#   libs PACKAGE     install libraries an installed package needs but doesn't declare
# Lines starting with "@" are read by the Windows side; everything else is log text.
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive LC_ALL=C.UTF-8
mode="$1"; shift
apps=/var/lib/debrunner

b64() { base64 -w0; }

# Only one of these at a time: closing the window leaves the current one running, and the next one waits for it.
exec 9> /run/debrunner.lock; flock 9

# Finish anything a previous run left half done, for example because the window was closed.
dpkg --configure -a

# Downloaded packages and package lists (about 200 MB) are fetched again when needed.
tidy() { apt-get clean; find /var/lib/apt/lists -type f -delete; fstrim / || true; }

# Many packages, Electron apps above all, use libraries they forget to list. Ask the program files themselves.
missing() {
    local files dirs
    files="$(dpkg -L "$1" | while read -r f; do if [ -f "$f" ] && [ ! -L "$f" ] && [ "$(head -c4 "$f" | tr -d '\0')" = $'\x7fELF' ]; then echo "$f"; fi; done)"
    [ -n "$files" ] || return 0
    dirs="$(grep -E '\.so(\.|$)' <<< "$files" | xargs -r -d '\n' -n1 dirname | sort -u | paste -sd: || true)" # libraries it brings along
    while read -r f; do LD_LIBRARY_PATH="$dirs" ldd "$f" 2>/dev/null || true; done <<< "$files" | awk '/not found/ && $1 ~ /\.so/ {print $1}' | sort -u
}
# Installs a library for package $1 and notes it in $1--libs, so it leaves with the last package that needs it.
# Libraries that belong to the container itself (installed by "base") are not noted.
add_lib() {
    if dpkg -s "$2" 2>/dev/null | grep -q '^Status: install ok installed' && [ -n "$(apt-mark showmanual "$2")" ] \
        && ! cat "$apps"/*--libs 2>/dev/null | grep -qxF "$2"; then return 0; fi
    apt-get install -y -q --no-install-recommends "$2" || return 1
    grep -qxF "$2" "$apps/$1--libs" 2>/dev/null || echo "$2" >> "$apps/$1--libs"
}
add_missing() {
    local so base ver p found round left
    # Loaded only while running, so the check below can't see them: sound and graphics.
    if dpkg -L "$1" | grep -q '/share/applications/.*\.desktop$'; then
        for p in libasound2t64 libpulse0 libgbm1; do add_lib "$1" "$p" || true; done
    fi
    for round in 1 2 3; do
        left="$(missing "$1")"; [ -n "$left" ] || return 0
        found=""
        for so in $left; do
            base="$(sed -E 's/\.so.*//; s/_/-/g' <<< "${so,,}")"; ver="$(sed -nE 's/.*\.so\.([0-9]+).*/\1/p' <<< "$so")"
            # Ubuntu names the package after the library: libfoo.so.2 is in libfoo2, libfoo-2 or libfoo2t64.
            for p in "$base${ver}t64" "$base$ver" "$base-${ver}t64" "$base-$ver" "$base"; do
                if apt-cache show "$p" >/dev/null 2>&1 && add_lib "$1" "$p"; then echo "$so: installed $p"; found=1; break; fi
            done
        done
        [ -n "$found" ] || break
    done
    left="$(missing "$1")"; [ -z "$left" ] || echo "Still missing:" $left
}

if [ "$mode" = libs ]; then apt-get update -q; add_missing "$1"; tidy; exit 0; fi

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
    mkdir -p "$apps"; tidy
    touch "$apps/ready"
    exit 0
fi

if [ "$mode" = remove ]; then
    pkg="$1"
    apt-get purge -y -q "$pkg"
    if [ -f "$apps/$pkg--libs" ]; then
        while read -r p; do
            grep -qxF "$p" $(ls "$apps"/*--libs | grep -vxF "$apps/$pkg--libs") /dev/null || apt-mark auto "$p" || true
        done < "$apps/$pkg--libs"
    fi
    apt-get autoremove -y -q --purge -o APT::AutoRemove::RecommendsImportant=false -o APT::AutoRemove::SuggestsImportant=false
    if [ -f "$apps/$pkg--icons" ]; then xargs -r -d '\n' rm -f < "$apps/$pkg--icons"; fi
    rm -f "$apps/$pkg"--*
    tidy
    exit 0
fi

# ---------- install ----------
deb="$1"
pkg="$(dpkg-deb -f "$deb" Package)" || { echo "@ERROR badfile"; exit 3; }
arch="$(dpkg-deb -f "$deb" Architecture)"
case "$arch" in amd64|all) ;; *) echo "@ERROR arch $arch"; exit 4 ;; esac

apt-get update -q
apt-get install -y -q --no-install-recommends --allow-downgrades --reinstall "$deb"
add_missing "$pkg"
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
        command -v rsvg-convert >/dev/null || apt-get install -y -q --no-install-recommends librsvg2-bin >&2 && apt-mark auto librsvg2-bin >&2 || true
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
    else printf '#!/bin/bash\nmkdir -p ~/.cache\nexport DEBRUNNER_ICON=%s\nsetsid perl %s/icon.pl > /dev/null 2>&1 < /dev/null &\nexec dbus-run-session -- %s "$@" > ~/.cache/%s.log 2>&1\n' "${script%.sh}.xicon" "$apps" "$run" "$pkg-$n" > "$script"
        # WSLg makes Start menu entries from this file; they should start the program the same way.
        codes="$(field "$f" Exec | sed 's/%%//g' | grep -oE '%[fFuU]' | head -1 || true)"
        awk -v x="Exec=$script $codes" '/^\[/{on=($0 ~ /^\[Desktop Entry\]/)} on && /^Exec=/{print x; next} {print}' "$f" > "$f.new" && cat "$f.new" > "$f"; rm -f "$f.new"
    fi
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
tidy
