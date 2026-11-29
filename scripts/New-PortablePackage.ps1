#Requires -Version 5.1
# 此脚本只用于用户明确要求的便携版发布；开发调试请双击根目录 Run-Development.cmd。
[CmdletBinding()]
param(
    [string] $DotNet = 'dotnet',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
    [string] $PackageName = 'XXB-win-x64-portable',
    [switch] $CreatePackage
)

$ErrorActionPreference = 'Stop'
if (!$CreatePackage) {
    Write-Host '开发调试不需要打包。请双击根目录 Run-Development.cmd；确认要发布便携版时使用 -CreatePackage。'
    exit 0
}

$dotnetExe = (Get-Command -Name $DotNet -CommandType Application).Source
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$archive = Join-Path $artifacts "$PackageName.zip"
if (Test-Path -LiteralPath $archive) {
    throw "Package already exists: $archive"
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) {
    throw 'Install Visual Studio Build Tools with the x64 C++ tools and a Windows SDK.'
}
$vsPath = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vsPath) {
    throw 'The Visual Studio x64 C++ tools were not found.'
}
Import-Module (Join-Path $vsPath 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $vsPath -SkipAutomaticLocation -Arch amd64 -HostArch amd64

$null = New-Item -ItemType Directory -Force -Path $artifacts
$stageName = 'portable-build-' + [Guid]::NewGuid().ToString('N')
$stage = Join-Path $artifacts $stageName
$package = Join-Path $stage 'XXB'
$app = Join-Path $package 'app'
$null = New-Item -ItemType Directory -Path $app

& $dotnetExe publish (Join-Path $root 'src/Desktop/Desktop.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -o $app
if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed with exit code $LASTEXITCODE." }

foreach ($required in @('XXB.exe', 'coreclr.dll', 'DirectML.dll', 'assets/fish/best.onnx',
        'assets/baixian/baixain.onnx', 'assets/haiyang/haiyang.onnx', 'assets/ocr/ch_PP-OCRv6_rec.onnx',
        'assets/ocr/ch_PP-OCRv6_det.onnx', 'assets/ocr/ppocrv6_tiny_dict.txt', 'assets/creature_catalog.xlsx')) {
    if (!(Test-Path -LiteralPath (Join-Path $app $required) -PathType Leaf)) {
        throw "Published application is missing $required."
    }
}

# ONNX Runtime imports these MSVC libraries even when it uses the CPU.
$crt = Join-Path $env:VCToolsRedistDir 'x64/Microsoft.VC143.CRT'
foreach ($library in @('msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')) {
    Copy-Item -LiteralPath (Join-Path $crt $library) -Destination $app
}
$null = New-Item -ItemType File -Path (Join-Path $app '.xxb-portable')

$launcher = Join-Path $root 'src/Launcher'
$icons = Join-Path $root 'src/Desktop/Assets'
$resource = Join-Path $stage 'Launcher.res'
$object = Join-Path $stage 'Launcher.obj'
$entryPoint = Join-Path $package 'XXB.exe'

& rc.exe /nologo /i $icons /fo $resource (Join-Path $launcher 'Launcher.rc')
if ($LASTEXITCODE -ne 0) { throw "Launcher resources failed with exit code $LASTEXITCODE." }
& cl.exe /nologo /W4 /WX /O2 /MT /utf-8 "/Fo$object" "/Fe$entryPoint" `
    (Join-Path $launcher 'Launcher.c') $resource /link /SUBSYSTEM:WINDOWS user32.lib
if ($LASTEXITCODE -ne 0) { throw "Launcher build failed with exit code $LASTEXITCODE." }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$stagedArchive = Join-Path $stage 'package.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($package, $stagedArchive, [IO.Compression.CompressionLevel]::Optimal, $true)
[IO.File]::Move($stagedArchive, $archive)

Write-Host "已生成便携包：$archive"
Write-Host "已保留打包暂存目录：$stage"
Get-Item -LiteralPath $archive
