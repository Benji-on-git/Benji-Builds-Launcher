$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $PSScriptRoot 'build\Preview'
New-Item -ItemType Directory -Force $out | Out-Null
$sources = @(Get-ChildItem core,src -Filter *.cs -File | ForEach-Object FullName)
& $compiler /nologo /target:winexe /platform:anycpu "/out:$out\BenjiBuilds.Launcher.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Web.Extensions.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Preview compilation failed' }
Copy-Item catalogue,resources -Destination $out -Recurse -Force
Write-Host "Preview built: $out\BenjiBuilds.Launcher.exe"
