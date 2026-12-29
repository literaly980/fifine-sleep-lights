$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '64-bit Windows with .NET Framework 4.8 is required.' }
$outDir = Join-Path $PSScriptRoot 'bin'
[void][System.IO.Directory]::CreateDirectory($outDir)
$info = [Diagnostics.ProcessStartInfo]::new()
$info.FileName = $compiler
$info.WorkingDirectory = $PSScriptRoot
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.Arguments = '/nologo /target:winexe /win32icon:moon.ico /platform:anycpu /optimize+ /debug- /codepage:65001 /out:bin\FifineSleepLights.exe /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Core.dll Hid.cs Lights.cs OpenRgb.cs App.cs'
$process = [Diagnostics.Process]::Start($info)
$out = $process.StandardOutput.ReadToEndAsync()
$err = $process.StandardError.ReadToEndAsync()
$process.WaitForExit()
if ($out.Result) { Write-Output $out.Result }
if ($err.Result) { Write-Output $err.Result }
if ($process.ExitCode) { throw "Build failed, exit code $($process.ExitCode)" }
Write-Output 'Built bin\FifineSleepLights.exe'
