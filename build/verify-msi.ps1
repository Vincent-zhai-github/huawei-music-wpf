$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$msi = (Get-ChildItem (Join-Path $root 'dist\*-0.1.12-x64.msi') | Select-Object -First 1).FullName
$expectedName = -join ([char]0x534E, [char]0x4E3A, [char]0x97F3, [char]0x4E50)
$wi = New-Object -ComObject WindowsInstaller.Installer
$db = $wi.OpenDatabase($msi, 0)

$fail = 0
function Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { Write-Output "PASS $name ($detail)" }
    else { Write-Output "FAIL $name ($detail)"; $script:fail += 1 }
}

$properties = @{}
$view = $db.OpenView("SELECT ``Property``, ``Value`` FROM ``Property``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $properties[[string]$row.StringData(1)] = [string]$row.StringData(2)
}
$view.Close()
Check 'ProductVersion' ($properties['ProductVersion'] -eq '0.1.12') $properties['ProductVersion']
Check 'ProductLanguage' ($properties['ProductLanguage'] -eq '2052') $properties['ProductLanguage']
Check 'ProductName' ($properties['ProductName'] -eq $expectedName) $properties['ProductName']
Check 'ALLUSERS' ($properties['ALLUSERS'] -eq '1') $properties['ALLUSERS']
Check 'ARPPRODUCTICON' ($properties['ARPPRODUCTICON'] -eq 'AppIcon') $properties['ARPPRODUCTICON']

$fileNames = New-Object System.Collections.ArrayList
$view = $db.OpenView("SELECT ``File``, ``FileName`` FROM ``File``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    [void]$fileNames.Add([string]$row.StringData(2))
}
$view.Close()
Check 'File rows' ($fileNames.Count -eq 7) "count=$($fileNames.Count)"
Check 'Main exe in File' (($fileNames | Where-Object { $_ -like '*HuaweiMusic.Wpf.exe' }).Count -eq 1) ($fileNames -join ',')
Check 'Native libs in File' ((@($fileNames | Where-Object { $_ -like '*_cor3.dll' -or $_ -like '*WebView2Loader.dll' })).Count -eq 6) ($fileNames -join ',')

$shortcutDirs = New-Object System.Collections.ArrayList
$shortcutIcons = New-Object System.Collections.ArrayList
$view = $db.OpenView("SELECT ``Shortcut``, ``Directory_``, ``Icon_`` FROM ``Shortcut``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    [void]$shortcutDirs.Add([string]$row.StringData(2))
    [void]$shortcutIcons.Add($(if ($row.IsNull(3)) { '' } else { [string]$row.StringData(3) }))
}
$view.Close()
Check 'Shortcut rows' ($shortcutDirs.Count -eq 2) "count=$($shortcutDirs.Count)"
Check 'Desktop shortcut dir' ($shortcutDirs -contains 'DesktopFolder') ($shortcutDirs -join ',')
Check 'Start menu shortcut dir' ($shortcutDirs -contains 'StartMenuDir') ($shortcutDirs -join ',')
Check 'Shortcut icon inherits exe' (($shortcutIcons | Where-Object { $_ -ne '' }).Count -eq 0) ($shortcutIcons -join ',')

$shortcutPropShortcuts = New-Object System.Collections.ArrayList
$shortcutPropNames = New-Object System.Collections.ArrayList
$shortcutPropValues = New-Object System.Collections.ArrayList
$view = $db.OpenView("SELECT * FROM ``MsiShortcutProperty``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    [void]$shortcutPropShortcuts.Add([string]$row.StringData(2))
    [void]$shortcutPropNames.Add([string]$row.StringData(3))
    [void]$shortcutPropValues.Add([string]$row.StringData(4))
}
$view.Close()
Check 'MsiShortcutProperty rows' ($shortcutPropShortcuts.Count -eq 2) "count=$($shortcutPropShortcuts.Count)"
Check 'AUMID property on both shortcuts' ((($shortcutPropNames -eq 'System.AppUserModel.ID').Count -eq 2) -and (($shortcutPropValues -eq 'HuaweiMusic.Desktop').Count -eq 2)) "names=$($shortcutPropNames -join ',') values=$($shortcutPropValues -join ',')"

$dirs = New-Object System.Collections.ArrayList
$view = $db.OpenView("SELECT ``Directory``, ``Directory_Parent``, ``DefaultDir`` FROM ``Directory``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    [void]$dirs.Add([string]$row.StringData(1))
}
$view.Close()
Check 'StartMenuDir standard parent' ($dirs -contains 'StartMenuDir') ($dirs -join ',')
Check 'DesktopFolder standard parent' ($dirs -contains 'DesktopFolder') ($dirs -join ',')

$controlCount = 0
$setupCount = 0
$pathEditAttrs = -1
$bmpCount = 0
$staleCount = 0
$view = $db.OpenView("SELECT ``Dialog_``, ``Control``, ``Type``, ``Attributes``, ``Text`` FROM ``Control``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $controlCount += 1
    $dialog = [string]$row.StringData(1)
    $control = [string]$row.StringData(2)
    $text = [string]$row.StringData(5)
    if ($dialog -eq 'SetupDlg') {
        $setupCount += 1
        if ($control -eq 'PathEdit') { $pathEditAttrs = [int]$row.IntegerData(4) }
    }
    if ($text -eq 'HMDialogBmp' -or $text -eq 'HMBannerBmp') { $bmpCount += 1 }
    if ($text -match 'WixUI_Bmp') { $staleCount += 1 }
}
$view.Close()
Check 'Control rows' ($controlCount -eq 189) "count=$controlCount"
Check 'SetupDlg controls' ($setupCount -eq 13) "count=$setupCount"
Check 'PathEdit attributes' ($pathEditAttrs -eq 11) "attrs=$pathEditAttrs"
Check 'Bitmap control refs' ($bmpCount -eq 16) "count=$bmpCount"
Check 'No stale bitmap refs' ($staleCount -eq 0) "stale=$staleCount"

$eventCount = 0
$browseOrders = New-Object System.Collections.ArrayList
$finishOrder = -1
$view = $db.OpenView("SELECT ``Dialog_``, ``Control_``, ``Event``, ``Argument``, ``Condition``, ``Ordering`` FROM ``ControlEvent``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $eventCount += 1
    $dialog = [string]$row.StringData(1)
    $control = [string]$row.StringData(2)
    $event = [string]$row.StringData(3)
    $order = [int]$row.IntegerData(6)
    if ($dialog -eq 'SetupDlg' -and $control -eq 'Browse') { [void]$browseOrders.Add($order) }
    if ($dialog -eq 'ExitDialog' -and $control -eq 'Finish' -and $event -eq 'EndDialog') { $finishOrder = $order }
}
$view.Close()
$sortedBrowse = @($browseOrders | Sort-Object)
Check 'ControlEvent rows' ($eventCount -eq 116) "count=$eventCount"
Check 'Browse event chain' (($sortedBrowse -join ',') -eq '1,2,3') ($sortedBrowse -join ',')
Check 'ExitDialog Finish EndDialog' ($finishOrder -eq 999) "order=$finishOrder"

$costSequence = -1
$view = $db.OpenView("SELECT ``Action``, ``Condition``, ``Sequence`` FROM ``InstallUISequence`` WHERE ``Action`` = 'CostFinalize'")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $costSequence = [int]$row.IntegerData(3)
}
$view.Close()
Check 'CostFinalize sequence' ($costSequence -eq 1000) "seq=$costSequence"

$componentRows = 0
$rememberedAttrs = 0
$view = $db.OpenView("SELECT ``Component``, ``Attributes`` FROM ``Component``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $componentRows += 1
    if ([string]$row.StringData(1) -eq 'RememberedInstallDir') { $rememberedAttrs = [int]$row.IntegerData(2) }
}
$view.Close()
Check 'Component rows' ($componentRows -eq 10) "count=$componentRows"
Check 'Remembered component permanent+regkeypath' ((($rememberedAttrs -band 16) -ne 0) -and (($rememberedAttrs -band 4) -ne 0)) "attrs=$rememberedAttrs"

$count = 0
$view = $db.OpenView("SELECT * FROM ``AppSearch``")
$view.Execute()
while ($null -ne ($view.Fetch())) { $count += 1 }
$view.Close()
Check 'AppSearch rows' ($count -eq 1) "count=$count"

$count = 0
$view = $db.OpenView("SELECT * FROM ``RegLocator``")
$view.Execute()
while ($null -ne ($view.Fetch())) { $count += 1 }
$view.Close()
Check 'RegLocator rows' ($count -eq 1) "count=$count"

$registryRows = 0
$installDirValue = ''
$view = $db.OpenView("SELECT ``Name``, ``Value`` FROM ``Registry``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $registryRows += 1
    if ([string]$row.StringData(1) -eq 'InstallDir') { $installDirValue = [string]$row.StringData(2) }
}
$view.Close()
Check 'Registry rows' ($registryRows -eq 5) "count=$registryRows"
Check 'Remembered registry value' ($installDirValue -eq '[INSTALLFOLDER]') $installDirValue

$count = 0
$view = $db.OpenView("SELECT * FROM ``CustomAction``")
$view.Execute()
while ($null -ne ($view.Fetch())) { $count += 1 }
$view.Close()
Check 'CustomAction rows' ($count -eq 3) "count=$count"

$welcomeOrders = @{}
$view = $db.OpenView("SELECT ``Event``, ``Ordering`` FROM ``ControlEvent`` WHERE ``Dialog_``='WelcomeDlg' AND ``Control_``='Next'")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $e = [string]$row.StringData(1)
    if ($e -eq 'DoAction' -or $e -eq 'SetTargetPath') { $welcomeOrders[$e] = [int]$row.IntegerData(2) }
}
$view.Close()
Check 'WelcomeDlg detect order' ($welcomeOrders['DoAction'] -eq 1) "order=$($welcomeOrders['DoAction'])"
Check 'WelcomeDlg SetTargetPath order' ($welcomeOrders['SetTargetPath'] -eq 3) "order=$($welcomeOrders['SetTargetPath'])"

$detectSeq = -1
$setFolderSeq = -1
$costExecuteSeq = -1
$view = $db.OpenView("SELECT ``Action``, ``Sequence`` FROM ``InstallExecuteSequence``")
$view.Execute()
while ($null -ne ($row = $view.Fetch())) {
    $a = [string]$row.StringData(1)
    if ($a -eq 'DetectPreviousInstall') { $detectSeq = [int]$row.IntegerData(2) }
    if ($a -eq 'SetInstallFolderFromSuggested') { $setFolderSeq = [int]$row.IntegerData(2) }
    if ($a -eq 'CostFinalize') { $costExecuteSeq = [int]$row.IntegerData(2) }
}
$view.Close()
Check 'Execute detect before CostFinalize' (($detectSeq -gt 0) -and ($detectSeq -lt $costExecuteSeq)) "detect=$detectSeq cost=$costExecuteSeq"
Check 'Execute setfolder after detect before CostFinalize' (($setFolderSeq -gt $detectSeq) -and ($setFolderSeq -lt $costExecuteSeq)) "set=$setFolderSeq detect=$detectSeq cost=$costExecuteSeq"

$db = $null
$wi = $null
Write-Output "FAILURES=$fail"
if ($fail -ne 0) { exit 1 }
