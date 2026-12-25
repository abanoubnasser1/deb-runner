# Deb Runner

Installs a Linux `.deb` program on Windows and gives it a desktop icon. You pick the file, it does the rest. The interface is in Arabic.

[Download the latest version](https://github.com/abanoubnasser1/deb-runner/releases/latest) · [About it](https://abanoubnasser.com/deb-runner) · [الشرح بالعربي](اقرأني.txt)

## What it does

1. Installs Microsoft's WSL engine if it is missing. Windows asks for permission, and may need a restart.
2. Creates a small Ubuntu 24.04 container named `DebRunner`, from Ubuntu's official base image, checked against a pinned SHA-256. This happens once.
3. Installs your `.deb` in it, along with the libraries the package asks for and any it needs but forgot to list.
4. Puts the program's icon on the desktop. It opens in an ordinary window.
5. Turns off the penguin that WSL stamps on program icons, with three lines in `.wslgconfig` in your user folder. This applies to every WSL container, from the next time WSL starts.

Windows fonts are available to the programs, and Desktop, Documents, Downloads and Pictures are linked to the real Windows folders. Save your work there: anything saved elsewhere stays inside the container.

Removing a program also removes the libraries only it needed, then shrinks the container's disk file, unless another program is open. The program's own settings and any files you saved are kept.

## Requirements

- Windows 11, or Windows 10 21H2 or newer, 64-bit, Intel or AMD
- 4 GB of free space and an internet connection
- An `amd64` package

## Limits

- Not every program will work. Ones that need kernel modules, hardware drivers or another distribution's libraries usually won't.
- Only install packages you trust. A program can reach your Windows files, just like any Windows program you run.
- The EXE isn't code-signed, so Windows may show a SmartScreen warning.

## Remove everything

This deletes every program installed with Deb Runner and any files saved inside the container:

```powershell
wsl --unregister DebRunner
```

Then delete the `DebRunner` folder in your user folder, the desktop icons, and the three `WESTON_RDPRAIL_SHELL` lines in `.wslgconfig` if you want the penguins back.

## Build

No SDK needed: it uses the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

`src/Engine.cs` handles WSL, packages and shortcuts, `src/container.sh` runs inside the container, `src/icon.pl` puts each program's icon on its windows, and `src/Window.xaml` is the interface. `build.ps1 -CliOut` builds a test command that uses a separate container.
