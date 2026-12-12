# 重新生成 src\app.ico（改了配色或形状后跑这个）
# 用法： pwsh -File tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null

$tool = Join-Path $bin 'makeicon.exe'
if (Test-Path $tool) { Remove-Item $tool -Force }

$args = @(
    '/nologo', '/target:exe', "/out:`"$tool`"",
    "/r:`"$(Join-Path $fw 'System.Drawing.dll')`"",
    "/r:`"$(Join-Path $fw 'System.dll')`"",
    "`"$(Join-Path $root 'tools\MakeIcon.cs')`""
)
Start-Process -FilePath $csc -ArgumentList $args -Wait -NoNewWindow `
    -RedirectStandardOutput (Join-Path $bin 'makeicon.out.txt') `
    -RedirectStandardError (Join-Path $bin 'makeicon.err.txt') | Out-Null

$log = (Get-Content (Join-Path $bin 'makeicon.out.txt') -Raw) + (Get-Content (Join-Path $bin 'makeicon.err.txt') -Raw)
if ($log -match 'error\s+CS\d+') { Write-Host $log; throw '生成器编译失败' }

$ico = Join-Path $root 'src\app.ico'
$png = Join-Path $root 'preview\out\00-icon.png'
& $tool $ico $png | Out-Null

if (-not (Test-Path $ico)) { throw "没有生成 $ico" }
Write-Host ("图标已生成: " + $ico + "  " + (Get-Item $ico).Length + " 字节")
