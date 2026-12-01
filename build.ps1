#Requires -Version 5.1
# 编译 UserDM.Wpf（.NET Framework 4.8，Release），输出单 exe 并打印 SHA256。
$ErrorActionPreference = 'Stop'

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectFile = Join-Path $projectDir 'UserDM.Wpf.csproj'

function Find-MSBuild {
    $vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vsWhere) {
        $installPath = & $vsWhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($installPath) {
            $candidate = Join-Path $installPath 'MSBuild\Current\Bin\MSBuild.exe'
            if (Test-Path $candidate) { return $candidate }
            $candidate = Join-Path $installPath 'MSBuild\15.0\Bin\MSBuild.exe'
            if (Test-Path $candidate) { return $candidate }
        }
    }

    $frameworkRoots = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319')
    )
    foreach ($root in $frameworkRoots) {
        $candidate = Join-Path $root 'MSBuild.exe'
        if (Test-Path $candidate) { return $candidate }
    }

    throw '未找到 MSBuild.exe。请安装 .NET Framework 4.8 开发工具包或 Visual Studio。'
}

$msbuild = Find-MSBuild
Write-Host "使用 MSBuild: $msbuild"
Write-Host "编译项目: $projectFile"
& $msbuild $projectFile /p:Configuration=Release /p:Platform=AnyCPU /v:minimal /nologo
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，MSBuild 退出码: $LASTEXITCODE"
}

$exePath = Join-Path $projectDir 'bin\Release\UserDM.exe'
if (-not (Test-Path $exePath)) {
    throw "未找到编译输出: $exePath"
}

$distDir = Join-Path $projectDir 'dist'
if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir | Out-Null
}
$distExe = Join-Path $distDir 'UserDM.exe'
Copy-Item -LiteralPath $exePath -Destination $distExe -Force

$hash = (Get-FileHash -LiteralPath $distExe -Algorithm SHA256).Hash
$size = (Get-Item -LiteralPath $distExe).Length
Write-Host "输出文件: $distExe"
Write-Host "文件大小: $size 字节"
Write-Host "SHA256:   $hash"
