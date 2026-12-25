$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$buildDir = Join-Path $repoRoot 'build'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsRoot = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsRoot) { throw 'VS with VC tools not found' }

$msvc = (Get-ChildItem (Join-Path $vsRoot 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdkRoot = 'C:\Program Files (x86)\Windows Kits\10'
$sdkVer = (Get-ChildItem (Join-Path $sdkRoot 'Include') -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name

$env:INCLUDE = "$msvc\include;$sdkRoot\Include\$sdkVer\um;$sdkRoot\Include\$sdkVer\shared;$sdkRoot\Include\$sdkVer\ucrt;$sdkRoot\Include\$sdkVer\winrt"
$env:LIB = "$msvc\lib\x64;$sdkRoot\Lib\$sdkVer\um\x64;$sdkRoot\Lib\$sdkVer\ucrt\x64"

$cl = Join-Path $msvc 'bin\Hostx64\x64\cl.exe'
& $cl /nologo /LD /MT /W3 /O2 /EHsc /DUNICODE /D_UNICODE `
    (Join-Path $buildDir 'PickFolderCA.cpp') `
    /Fe:(Join-Path $buildDir 'PickFolderCA.dll') `
    /Fo:(Join-Path $buildDir 'PickFolderCA.obj') `
    /link /INCREMENTAL:NO
if ($LASTEXITCODE -ne 0) { throw 'PickFolderCA compile failed' }

Remove-Item (Join-Path $buildDir 'PickFolderCA.obj') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $buildDir 'PickFolderCA.dll.exp') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $buildDir 'PickFolderCA.dll.lib') -ErrorAction SilentlyContinue

Write-Host "built: $(Join-Path $buildDir 'PickFolderCA.dll')"
