<#
.SYNOPSIS
    打包 macOS 版 Axphi: 发布 (自带运行时) → 组装 Axphi.app → 压成保留可执行权限的 zip。可以在 Windows 上运行。

.DESCRIPTION
    每个架构生成一个 zip (Axphi-macos-arm64.zip: Apple 芯片; Axphi-macos-x64.zip: Intel 芯片),
    里面是 Axphi.app; 脚本旁边有 使用说明.txt (不在仓库里) 时一起放进去。

    .NET 10 SDK 交叉发布时只给主可执行文件做 ad-hoc 签名, 整个 .app 的签名要用 -Codesign 指定的 rcodesign 补上。
    没有开发者证书和公证, 第一次打开要在 系统设置 → 隐私与安全性 里允许。

    Windows 上压 zip 不会记录 Unix 权限, 这里用 System.IO.Compression 手动写入 (可执行文件 0755, 其余 0644),
    否则在 mac 上解压后 Axphi 不能执行。

.PARAMETER OutDir
    输出目录 (发布的中间文件、.app 和 zip 都在这里)。默认是仓库下的 artifacts/mac。

.PARAMETER Runtimes
    要打包的架构, 默认 osx-arm64 和 osx-x64。

.PARAMETER Version
    写进 Info.plist 的版本号。

.PARAMETER Codesign
    rcodesign (apple-codesign, https://github.com/indygreg/apple-platform-rs) 可执行文件的路径。
    给出时对整个 Axphi.app 做 ad-hoc 签名 (所有 Mach-O 加上 Info.plist 与资源封印):
    签名完整的 .app 第一次打开时, 用户可以在 系统设置 → 隐私与安全性 里点"仍要打开";
    不签名的话系统会说"已损坏", 只能用终端命令去掉隔离属性。

.EXAMPLE
    pwsh build/mac/package-mac.ps1 -OutDir D:\temp\axphi-mac
#>
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '../../artifacts/mac'),
    [string[]]$Runtimes = @('osx-arm64', 'osx-x64'),
    [string]$Version = '0.1.0',
    [string]$Codesign = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $repo 'src/Axphi.Avalonia/Axphi.Avalonia.csproj'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

<#
  在 Windows 上 .NET 写 zip 时, 中央目录里每一项的"创建系统"(version made by 的高字节) 是 0 (MS-DOS),
  mac 的解压工具这时会忽略 external attributes 里的 Unix 权限。把它改成 3 (Unix)。
  只处理普通 zip (不含 zip64, 这里的包远小于 4 GB)。
#>
function Set-ZipMadeByUnix([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    # 从尾部找"中央目录结束"记录 (签名 0x06054b50)
    $eocd = -1
    for ($i = $bytes.Length - 22; $i -ge [Math]::Max(0, $bytes.Length - 65557); $i--) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4b -and $bytes[$i + 2] -eq 0x05 -and $bytes[$i + 3] -eq 0x06) { $eocd = $i; break }
    }
    if ($eocd -lt 0) { throw "找不到 zip 的中央目录: $path" }
    $count = [BitConverter]::ToUInt16($bytes, $eocd + 10)
    $offset = [int][BitConverter]::ToUInt32($bytes, $eocd + 16)
    for ($n = 0; $n -lt $count; $n++) {
        if ([BitConverter]::ToUInt32($bytes, $offset) -ne 0x02014b50) { throw "zip 中央目录格式不对 (第 $n 项)" }
        $bytes[$offset + 5] = 3 # version made by: 高字节 = 主机系统, 3 = Unix
        $nameLen = [BitConverter]::ToUInt16($bytes, $offset + 28)
        $extraLen = [BitConverter]::ToUInt16($bytes, $offset + 30)
        $commentLen = [BitConverter]::ToUInt16($bytes, $offset + 32)
        $offset += 46 + $nameLen + $extraLen + $commentLen
    }
    [System.IO.File]::WriteAllBytes($path, $bytes)
}

# 需要可执行权限的文件 (.app/Contents/MacOS 下的相对路径)
$executables = @('Axphi', 'createdump')

foreach ($rid in $Runtimes) {
    Write-Host "== $rid ==" -ForegroundColor Cyan
    $publish = Join-Path $OutDir "publish/$rid"
    $bin = Join-Path $OutDir 'bin/'
    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }

    dotnet publish $project -c Release -r $rid --self-contained true -o $publish "-p:BaseOutputPath=$bin" -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish ($rid) 失败" }

    # ---- 组装 Axphi.app ----
    $stage = Join-Path $OutDir "stage/$rid"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    $app = Join-Path $stage 'Axphi.app'
    $macos = Join-Path $app 'Contents/MacOS'
    $resources = Join-Path $app 'Contents/Resources'
    New-Item -ItemType Directory -Force $macos, $resources | Out-Null
    Copy-Item -Recurse -Path (Join-Path $publish '*') -Destination $macos

    $plist = Get-Content -Raw (Join-Path $PSScriptRoot 'Info.plist')
    $plist = $plist.Replace('$(Version)', $Version)
    [System.IO.File]::WriteAllText((Join-Path $app 'Contents/Info.plist'), $plist, [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::WriteAllText((Join-Path $app 'Contents/PkgInfo'), 'APPL????', [System.Text.UTF8Encoding]::new($false))
    $readme = Join-Path $PSScriptRoot '使用说明.txt'
    if (Test-Path $readme) { Copy-Item $readme $stage }

    # ---- ad-hoc 签名整个 .app ----
    if ($Codesign) {
        & $Codesign sign $app
        if ($LASTEXITCODE -ne 0) { throw "签名 ($rid) 失败" }
    }
    else {
        Write-Warning '没有指定 -Codesign: .app 没有完整签名, 用户打开时会被提示"已损坏"。'
    }

    # ---- 压 zip (写入 Unix 权限) ----
    $arch = $rid -replace '^osx-', ''
    $zipPath = Join-Path $OutDir "Axphi-macos-$arch.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = Get-ChildItem -Recurse -File $stage
        foreach ($f in $files) {
            $rel = [System.IO.Path]::GetRelativePath($stage, $f.FullName).Replace('\', '/')
            $entry = [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal)
            $isExec = $rel.StartsWith('Axphi.app/Contents/MacOS/') -and ($executables -contains $f.Name)
            $mode = if ($isExec) { 0x81ED } else { 0x81A4 } # 0100755 / 0100644 (普通文件)
            $entry.ExternalAttributes = $mode -shl 16
        }
    }
    finally {
        $zip.Dispose()
    }
    Set-ZipMadeByUnix $zipPath
    Write-Host "-> $zipPath" -ForegroundColor Green
}
