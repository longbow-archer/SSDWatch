#Requires -Version 5.1
<#
.SYNOPSIS
    一键构建 SSD 写入卫士 (SSDWatch) Release 单文件可执行程序
.EXAMPLE
    .\build-release.ps1
    .\build-release.ps1 -SelfContained
#>
param(
    [switch]$SelfContained  # 如需在未安装 .NET 8 桌面运行库的电脑上直接运行，可加此参数打包独立版
)

$ErrorActionPreference = "Stop"
$projPath = Join-Path $PSScriptRoot "SSDWatchApp\SSDWatch.csproj"
$pubDir   = Join-Path $PSScriptRoot "SSDWatchApp\publish"
$outExe   = Join-Path $PSScriptRoot "SSDWatch.exe"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "未检测到 .NET SDK，请先安装 .NET 8 SDK：https://dotnet.microsoft.com/download/dotnet/8.0"
    exit 1
}

if (Test-Path $pubDir) {
    Remove-Item -Path $pubDir -Recurse -Force
}

$scFlag = if ($SelfContained) { "true" } else { "false" }
Write-Host "正在构建 SSDWatch Release 单文件 (SelfContained=$scFlag)..." -ForegroundColor Cyan

dotnet publish $projPath `
    -c Release `
    -r win-x64 `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -o $pubDir

if ($LASTEXITCODE -ne 0) {
    Write-Error "构建失败，请检查上方编译输出。"
    exit $LASTEXITCODE
}

$builtExe = Join-Path $pubDir "SSDWatch.exe"
if (-not (Test-Path $builtExe)) {
    Write-Error "未在输出目录找到 SSDWatch.exe。"
    exit 1
}

try {
    Copy-Item -Path $builtExe -Destination $outExe -Force
    $sizeKB = [math]::Round((Get-Item $outExe).Length / 1KB, 1)
    Write-Host "构建成功！已输出到: $outExe ($sizeKB KB)" -ForegroundColor Green
} catch {
    Write-Warning "构建产物已生成在 $builtExe，但复制到根目录失败（可能 SSDWatch.exe 正在运行，请先从托盘退出后再复制）。"
}
