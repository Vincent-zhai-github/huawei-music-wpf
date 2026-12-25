$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$msiFile = Get-ChildItem (Join-Path $repoRoot 'dist\*-0.1.12-x64.msi') | Select-Object -First 1
if (-not $msiFile) { throw 'msi not found in dist' }
$msiPath = $msiFile.FullName

$wi = New-Object -ComObject WindowsInstaller.Installer
$db = $wi.OpenDatabase($msiPath, 1)

$targets = @(
    @('WixUI_Bmp_Dialog', 'HMDialogBmp'),
    @('WixUI_Bmp_Banner', 'HMBannerBmp')
)

foreach ($pair in $targets) {
    $v = $db.OpenView("UPDATE ``Control`` SET ``Text`` = '" + $pair[1] + "' WHERE ``Text`` = '" + $pair[0] + "'")
    $v.Execute()
    $v.Close()
}

$db.Commit()
$db = $null
$wi = $null
"retargeted bitmap control references in $msiPath"
