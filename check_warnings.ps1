#Requires -Version 5.1
# 全量重编译并统计警告/错误（build.ps1 用 /v:minimal，看不到 warning）。
$ErrorActionPreference = 'Stop'

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectFile = Join-Path $projectDir 'UserDM.Wpf.csproj'

$vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$installPath = & $vsWhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
$msbuild = Join-Path $installPath 'MSBuild\Current\Bin\MSBuild.exe'

$log = Join-Path $projectDir 'build_warncheck.log'
$out = & $msbuild $projectFile /p:Configuration=Release /p:Platform=AnyCPU /v:normal /nologo /t:Rebuild 2>&1
$out | Set-Content -LiteralPath $log -Encoding UTF8

$warn = @($out | Where-Object { $_ -match ': warning ' })
$err = @($out | Where-Object { $_ -match ': error ' })
Write-Host ("WARNINGS={0} ERRORS={1}" -f $warn.Count, $err.Count)
foreach ($w in $warn) { Write-Host $w }
foreach ($e in $err) { Write-Host $e }
if (($warn.Count + $err.Count) -gt 0) { exit 1 }
exit 0
