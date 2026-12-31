[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$Runtime = "win-x64",
    [string]$Channel = "",
    [string]$OutputDir = "",
    [string]$RepoUrl = "https://github.com/Vincent-zhai-github/huawei-music-wpf",
    [switch]$DownloadPrevious,
    [switch]$UploadGitHub,
    [switch]$PublishRelease,
    [switch]$BuildCustomDirInstaller,
    [string]$GitHubToken = $env:GITHUB_TOKEN
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
cmd /c "chcp 65001 >nul" 2>$null

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props") -Encoding UTF8
        $Version = ($props.Project.PropertyGroup.Version | Select-Object -First 1).Trim()
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not determine version from Directory.Build.props or -Version."
    }

    $vpkPath = $null
    $vpkCmd = Get-Command vpk -ErrorAction SilentlyContinue
    if ($null -ne $vpkCmd) {
        $vpkPath = $vpkCmd.Source
    } else {
        $globalTool = Join-Path $env:USERPROFILE ".dotnet\tools\vpk.exe"
        if (-not (Test-Path $globalTool)) {
            Write-Host "Installing Velopack CLI tool (vpk)..."
            dotnet tool install -g vpk
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to install vpk CLI tool."
            }
        }
        $vpkPath = $globalTool
    }
    if (-not (Test-Path $vpkPath)) {
        throw "vpk executable not found at $vpkPath"
    }

    if ([string]::IsNullOrWhiteSpace($Channel)) {
        $Channel = if ($Runtime -eq "win-x64") { "win" } else { $Runtime }
    }

    if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        $OutputDir = if ($Channel -eq "win") { "dist\velopack" } else { "dist\velopack-$Channel" }
    }

    $publishDir = Join-Path $repoRoot "artifacts\publish-velopack-$Runtime"
    $releaseDir = Join-Path $repoRoot $OutputDir
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

    if ($DownloadPrevious) {
        Write-Host "Downloading previous releases ($Channel) from $RepoUrl for delta generation..."
        $dlArgs = @("download", "github", "--repoUrl", $RepoUrl, "--outputDir", $releaseDir, "--channel", $Channel)
        if (-not [string]::IsNullOrWhiteSpace($GitHubToken)) {
            $dlArgs += @("--token", $GitHubToken)
        }
        $prevPref = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            & $vpkPath @dlArgs
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "Downloading previous release returned exit code $LASTEXITCODE (normal on first release); continuing with full package only."
            }
        } catch {
            Write-Warning "Downloading previous release failed (normal on first release): $($_.Exception.Message)"
        } finally {
            $ErrorActionPreference = $prevPref
        }

        $targetVer = [version]$Version
        $prunedAny = $false
        foreach ($pkg in @(Get-ChildItem -Path $releaseDir -Filter "*.nupkg" -ErrorAction SilentlyContinue)) {
            if ($pkg.Name -match '-(\d+\.\d+\.\d+)(?:-.+)?\.nupkg$') {
                $pkgVer = [version]$Matches[1]
                if ($pkgVer -ge $targetVer) {
                    Write-Host "Removing existing package $($pkg.Name) (>= $Version) so v$Version can be repacked..."
                    Remove-Item -Force $pkg.FullName
                    $prunedAny = $true
                }
            }
        }
        if ($prunedAny) {
            Remove-Item -Force (Join-Path $releaseDir "releases.$Channel.json") -ErrorAction SilentlyContinue
            Remove-Item -Force (Join-Path $releaseDir "RELEASES") -ErrorAction SilentlyContinue
        }
    }

    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    Write-Host "Publishing HuaweiMusic.Wpf v$Version ($Runtime)..."
    dotnet publish "src\HuaweiMusic.Wpf\HuaweiMusic.Wpf.csproj" `
        -c Release `
        -r $Runtime `
        --self-contained true `
        -p:Version=$Version `
        -p:PublishSingleFile=false `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed."
    }

    Write-Host "Packing Velopack release v$Version ($Runtime / $Channel) into $releaseDir..."
    & $vpkPath pack `
        --packId "HuaweiMusic" `
        --packTitle "HuaweiMusic" `
        --packVersion $Version `
        --packDir $publishDir `
        --mainExe "HuaweiMusic.Wpf.exe" `
        --icon "src\HuaweiMusic.Wpf\Assets\app.ico" `
        --outputDir $releaseDir `
        --runtime $Runtime `
        --channel $Channel
    if ($LASTEXITCODE -ne 0) {
        throw "vpk pack failed."
    }

    if ($BuildCustomDirInstaller) {
        $iscc = Get-Command iscc -ErrorAction SilentlyContinue
        if ($null -eq $iscc) {
            $candidates = @(
                "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
            )
            foreach ($candidate in $candidates) {
                if (Test-Path $candidate) {
                    $iscc = Get-Command $candidate
                    break
                }
            }
        }

        if ($null -eq $iscc) {
            throw "Inno Setup (ISCC.exe) was not found. Install Inno Setup 6 or run without -BuildCustomDirInstaller."
        }

        Write-Host "Building custom-directory installer ($Channel) via Inno Setup..."
        & $iscc.Source "/DAppVersion=$Version" "/DVelopackDir=$releaseDir" "/DChannel=$Channel" "build\installer-velopack.iss"
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC build failed."
        }
    }

    if ($UploadGitHub) {
        if ([string]::IsNullOrWhiteSpace($GitHubToken)) {
            throw "GitHubToken (or GITHUB_TOKEN env var) is required for -UploadGitHub."
        }

        $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
        if ($null -ne $ghCmd) {
            $prevPref = $ErrorActionPreference
            $ErrorActionPreference = "Continue"
            try {
                $env:GH_TOKEN = $GitHubToken
                & $ghCmd.Source release view "v$Version" 2>$null | Out-Null
                if ($LASTEXITCODE -eq 0) {
                    Write-Host "Removing existing GitHub release v$Version before re-uploading..."
                    & $ghCmd.Source release delete "v$Version" --yes
                }
            } finally {
                $ErrorActionPreference = $prevPref
            }
        }

        Write-Host "Uploading Velopack release v$Version ($Channel) to $RepoUrl..."
        $uploadArgs = @(
            "upload", "github",
            "--repoUrl", $RepoUrl,
            "--token", $GitHubToken,
            "--outputDir", $releaseDir,
            "--channel", $Channel,
            "--releaseName", "华为音乐 v$Version",
            "--tag", "v$Version"
        )
        if ($PublishRelease) {
            $uploadArgs += "--publish"
        }

        & $vpkPath @uploadArgs
        if ($LASTEXITCODE -ne 0) {
            throw "vpk upload github failed."
        }
    }

    Write-Host "Done! Velopack artifacts are in: $releaseDir"
}
finally {
    Pop-Location
}
