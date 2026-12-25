#!/usr/bin/perl
# Puts programs' own icons on their windows. WSLg finds icons by comparing the window's class with the last part of a
# .desktop file's name, so "md.obsidian.Obsidian" is never found and shows a penguin. An icon set on the window always wins.
# Speaks to the X server directly, because the container has no small tool that can set an image this size.
# One copy runs while any program is open. Each launcher sets DEBRUNNER_ICON, which the program keeps even when it
# restarts itself. The file it names holds width, height, then ARGB pixels, all 32-bit little endian.
use strict; use warnings; use Socket; use Fcntl ':flock';
open my $lock, '>', "$ENV{HOME}/.cache/debrunner-icons.lock" or exit; flock $lock, LOCK_EX | LOCK_NB or exit;
my $sock; my $seq = 0; my %done; my %atom;
$SIG{PIPE} = 'IGNORE'; open STDERR, '>', '/dev/null';

sub slurp { local $/; open my $f, '<:raw', $_[0] or return ''; <$f> // '' }
sub icon {
    # Programs built on Chromium wipe their own environment, so ask the processes above them, then see which package owns the file.
    for (my ($p, $n) = ($_[0], 0); $p > 1 && $n < 8; $n++) {
        return slurp($1) if slurp("/proc/$p/environ") =~ m{(?:^|\0)DEBRUNNER_ICON=(/var/lib/debrunner/[^\0/]+)};
        ($p) = slurp("/proc/$p/stat") =~ /^.*\)\s+\S+\s+(\d+)/s or last;
    }
    my $exe = readlink "/proc/$_[0]/exe" or return '';
    for my $file (glob '/var/lib/debrunner/*--1.xicon') {
        my ($pkg) = $file =~ m{([^/]+)--1\.xicon$};
        for (glob "/var/lib/dpkg/info/$pkg.list /var/lib/dpkg/info/$pkg:*.list") { return slurp($file) if slurp($_) =~ /^\Q$exe\E$/m }
    }
    '';
}
sub get { my $n = shift; my $b = ''; while (length $b < $n) { my $r = sysread $sock, $b, $n - length $b, length $b; exit unless $r } $b }
sub put { my $b = shift; $seq = ($seq + 1) & 0xffff; my $o = 0; while ($o < length $b) { my $w = syswrite $sock, $b, length($b) - $o, $o; exit unless $w; $o += $w } }
sub reply {
    while (1) {
        my $h = get(32); my ($type, $s, $n) = unpack 'C x S L', $h;
        if ($type == 1) { return $h . get(4 * $n) }
        return if $type == 0 && $s == $seq; # this request failed, for example because the window has just closed
    }
}
sub atom { my $n = shift; return $atom{$n} if $atom{$n}; my $l = length $n; my $p = ($l + 3) >> 2;
    put(pack 'C C S S x2 a' . $p * 4, 16, 0, 2 + $p, $l, $n); $atom{$n} = unpack 'x8 L', reply() }
sub prop { my ($w, $a, $max) = @_; put(pack 'C C S L5', 20, 0, 6, $w, atom($a), 0, 0, $max); my $r = reply() or return;
    my ($fmt, $n) = unpack 'x C x14 L', $r; $fmt ? substr($r, 32, $n * $fmt / 8) : undef }
sub children { put(pack 'C x S L', 15, 2, $_[0]); my $r = reply() or return; unpack 'L*', substr $r, 32, 4 * unpack 'x16 S', $r }

socket $sock, PF_UNIX, SOCK_STREAM, 0 or exit;
my ($d) = ($ENV{DISPLAY} // ':0') =~ /:(\d+)/;
for (1 .. 20) { last if connect $sock, pack_sockaddr_un("/tmp/.X11-unix/X$d"); exit if $_ == 20; sleep 1 }
syswrite $sock, pack 'a x S4 x2', 'l', 11, 0, 0, 0;
my ($ok, $len) = unpack 'C x5 S', get(8); my $setup = get(4 * $len); exit unless $ok == 1;
my ($vendor, $formats) = unpack 'x16 S x3 C', $setup;
my $root = unpack 'L', substr $setup, 32 + (($vendor + 3) & ~3) + 8 * $formats;

my $open; # program windows seen in this round
sub visit {
    my ($w, $depth) = @_;
    my $pid = unpack 'L', prop($w, '_NET_WM_PID', 1) // ''; $open++ if $pid;
    if ($pid && !$done{"$w $pid"} && prop($w, 'WM_STATE', 2)) {
        $done{"$w $pid"} = 1; my $icon = icon($pid);
        my (undef, $class) = split /\0/, prop($w, 'WM_CLASS', 64) // '';
        my $known = grep { s{.*/|\.desktop$}{}g; s/.*\.(?=.)//; $_ eq ($class // '') } glob '/usr/share/applications/*.desktop';
        if (length($icon) > 8 && !$known && !length(prop($w, '_NET_WM_ICON', 1) // '')) {
            put(pack('C C S L3 C x3 L', 18, 0, 6 + length($icon) / 4, $w, atom('_NET_WM_ICON'), 6, 32, length($icon) / 4) . $icon);
        }
    }
    if ($depth < 3) { visit($_, $depth + 1) for children($w) }
}
for (my $idle = 0; $idle < 60; sleep 1) { $open = 0; visit($root, 0); $idle = $open ? 0 : $idle + 1 }
