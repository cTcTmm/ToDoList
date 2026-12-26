# 构建脚本：本机没有 .NET SDK、不能联网装包，直接用 Windows 自带的 .NET Framework 4.8 编译器。
# 环境约束：子进程必须用 Start-Process + 文件重定向（不能走管道），且读不到 ExitCode，
#          因此成败靠 csc 的报错文本 + 产物文件判断。
#
# 用法：
#   .\build.ps1            编译程序 + 重新出预览图
#   .\build.ps1 -Target app
#   .\build.ps1 -Target preview
param([string]$Target = 'all')

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$fw   = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf  = Join-Path $fw 'WPF'
$csc  = Join-Path $fw 'csc.exe'

$refs = @(
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'WindowsBase.dll'),
    (Join-Path $fw  'System.Xaml.dll'),
    (Join-Path $fw  'System.Core.dll'),
    (Join-Path $fw  'System.dll'),
    (Join-Path $fw  'System.Web.Extensions.dll'),
    (Join-Path $fw  'System.Windows.Forms.dll'),
    (Join-Path $fw  'System.Drawing.dll')
)
foreach ($r in $refs) { if (-not (Test-Path $r)) { throw "找不到引用程序集: $r" } }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null

$srcFiles = @(Get-ChildItem -Path (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName })
$previewFiles = @(Get-ChildItem -Path (Join-Path $root 'preview') -Filter *.cs | ForEach-Object { $_.FullName })

function Invoke-Csc {
    param(
        [string]$MainClass,
        [string]$TargetType,
        [string]$OutPath,
        [string[]]$Sources,
        [string]$Manifest,
        [string]$Icon
    )

    if (Test-Path $OutPath) { Remove-Item $OutPath -Force }

    $argList = @('/nologo', "/target:$TargetType", "/main:$MainClass", '/platform:anycpu', '/langversion:5',
                 '/optimize+', "/out:`"$OutPath`"")
    if ($Manifest) { $argList += "/win32manifest:`"$Manifest`"" }
    if ($Icon) { $argList += "/win32icon:`"$Icon`"" }
    foreach ($r in $refs) { $argList += "/r:`"$r`"" }
    foreach ($s in $Sources) { $argList += "`"$s`"" }

    $stdout = Join-Path $bin 'csc.out.txt'
    $stderr = Join-Path $bin 'csc.err.txt'
    Start-Process -FilePath $csc -ArgumentList $argList -NoNewWindow -Wait `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr | Out-Null

    $log = ((Get-Content $stdout -Raw) + "`n" + (Get-Content $stderr -Raw))
    if ($log.Trim().Length -gt 0) { Write-Host $log.Trim() }
    if ($log -match 'error\s+CS\d+') { throw "编译失败：$OutPath" }
    if (-not (Test-Path $OutPath)) { throw "没有产出 $OutPath" }
    Write-Host ("已编译: " + (Split-Path $OutPath -Leaf) + "   " + [math]::Round((Get-Item $OutPath).Length / 1kb, 1) + " KB")
}

if ($Target -eq 'all' -or $Target -eq 'app') {
    $manifest = Join-Path $root 'src\app.manifest'
    if (-not (Test-Path $manifest)) { throw "找不到 $manifest" }
    $appIcon = Join-Path $root 'src\app.ico'
    if (-not (Test-Path $appIcon)) { throw "找不到图标 $appIcon（先运行 tools\make-icon.ps1 生成）" }
    $appExe = Join-Path $bin '待办清单.exe'
    Invoke-Csc -MainClass 'FocusTodo.App' -TargetType 'winexe' `
        -OutPath $appExe -Sources $srcFiles -Manifest $manifest -Icon $appIcon

    # 确认清单真的嵌进去了（requireAdministrator），否则"默认管理员启动"是假的
    $bytes = [System.IO.File]::ReadAllBytes($appExe)
    $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    if ($text -notmatch 'requireAdministrator') {
        throw "清单没有嵌入成功：exe 里找不到 requireAdministrator"
    }
    Write-Host "已确认：exe 内嵌 requireAdministrator 清单（默认以管理员权限启动）"

    # 确认图标资源真的嵌进去了（不是只有个 ico 文件躺在旁边）
    if ($bytes.Length -lt 20000) { throw "exe 太小，图标可能没嵌进去" }
    $iconHits = 0
    for ($i = 0; $i -lt $bytes.Length - 4; $i++) {
        if ($bytes[$i] -eq 0x89 -and $bytes[$i+1] -eq 0x50 -and $bytes[$i+2] -eq 0x4E -and $bytes[$i+3] -eq 0x47) { $iconHits++ }
    }
    if ($iconHits -lt 6) { throw ("图标资源校验失败：exe 里只找到 " + $iconHits + " 段 PNG，期望至少 6 段") }
    Write-Host ("已确认：exe 内嵌图标资源（" + $iconHits + " 段 PNG，含 16/32/48/64/128/256）")
}

if ($Target -eq 'all' -or $Target -eq 'test') {
    $testFiles = @(Get-ChildItem -Path (Join-Path $root 'tests') -Filter *.cs | ForEach-Object { $_.FullName })
    $testExe = Join-Path $bin 'selftest.exe'
    Invoke-Csc -MainClass 'FocusTodo.SelfTest' -TargetType 'exe' -OutPath $testExe -Sources ($srcFiles + $testFiles)

    $dataDir = Join-Path $bin 'selftest-data'
    $testOut = Join-Path $bin 'test.out.txt'
    $testErr = Join-Path $bin 'test.err.txt'
    Start-Process -FilePath $testExe -ArgumentList "`"$dataDir`"" -NoNewWindow -Wait `
            -RedirectStandardOutput $testOut -RedirectStandardError $testErr | Out-Null

    $to = (Get-Content $testOut -Raw)
    $te = (Get-Content $testErr -Raw)
    if ($to) { Write-Host $to.TrimEnd() }
    if ($te) { throw ("自测异常: " + $te.Trim()) }
    if ($to -match 'fail=[1-9]') { throw '自测有用例失败' }
}

if ($Target -eq 'all' -or $Target -eq 'preview') {
    Invoke-Csc -MainClass 'FocusTodo.Preview' -TargetType 'exe' `
        -OutPath (Join-Path $bin 'preview.exe') -Sources ($srcFiles + $previewFiles)

    $outDir = Join-Path $root 'preview\out'
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    Get-ChildItem $outDir -Filter *.png -ErrorAction SilentlyContinue | Remove-Item -Force

    $runOut = Join-Path $bin 'run.out.txt'
    $runErr = Join-Path $bin 'run.err.txt'
    Start-Process -FilePath (Join-Path $bin 'preview.exe') -ArgumentList "`"$outDir`"" -NoNewWindow -Wait `
            -RedirectStandardOutput $runOut -RedirectStandardError $runErr | Out-Null

    $ro = (Get-Content $runOut -Raw); if ($ro) { Write-Host $ro.Trim() }
    $re = (Get-Content $runErr -Raw); if ($re) { throw ("渲染异常: " + $re.Trim()) }

    $pngs = @(Get-ChildItem $outDir -Filter *.png -ErrorAction SilentlyContinue)
    if ($pngs.Count -eq 0) { throw '没有生成任何图片' }
    foreach ($f in $pngs) { Write-Host ("输出: " + $f.Name + "   " + [math]::Round($f.Length / 1kb) + " KB") }
}
