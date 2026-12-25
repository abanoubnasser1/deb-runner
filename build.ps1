# Builds "Deb Runner.exe" with the C# compiler that ships with Windows. -CliOut <file> builds the test command instead, -ShotOut <file> the screenshot command.
param([string]$CliOut, [string]$ShotOut)
$fw = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$refs = "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll", "$fw\System.Xaml.dll", "$fw\System.Core.dll", "$fw\Microsoft.CSharp.dll", "$fw\System.Drawing.dll" | ForEach-Object { "/r:$_" }
$res = "/resource:$PSScriptRoot\src\container.sh,container.sh", "/resource:$PSScriptRoot\src\icon.pl,icon.pl", "/resource:$PSScriptRoot\src\rootfs.sha256,rootfs.sha256", "/resource:$PSScriptRoot\src\Window.xaml,Window.xaml", "/resource:$PSScriptRoot\src\icon.png,icon.png"
if ($CliOut) { & "$fw\csc.exe" /nologo /codepage:65001 /platform:x64 /target:exe "/out:$CliOut" $refs $res "$PSScriptRoot\src\Engine.cs" "$PSScriptRoot\tests\Cli.cs" }
elseif ($ShotOut) { & "$fw\csc.exe" /nologo /codepage:65001 /platform:x64 /target:exe /main:DebRunner.Shot "/out:$ShotOut" $refs $res "$PSScriptRoot\src\Engine.cs" "$PSScriptRoot\src\Window.cs" "$PSScriptRoot\tests\Shot.cs" }
else { & "$fw\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe "/win32icon:$PSScriptRoot\src\icon.ico" "/out:$PSScriptRoot\Deb Runner.exe" $refs $res "$PSScriptRoot\src\Engine.cs" "$PSScriptRoot\src\Window.cs" }
exit $LASTEXITCODE
