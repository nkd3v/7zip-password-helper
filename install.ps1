# SPDX-License-Identifier: GPL-3.0-or-later
<#
.SYNOPSIS
    Installs or updates 7-Zip Password Helper for the current Windows user.

.DESCRIPTION
    Install, or update to the latest release (run the same line again any time):

        irm https://raw.githubusercontent.com/nkd3v/7zip-password-helper/main/install.ps1 | iex

    Uninstall:

        & ([scriptblock]::Create((irm https://raw.githubusercontent.com/nkd3v/7zip-password-helper/main/install.ps1))) -Uninstall

    The app is installed to %LOCALAPPDATA%\Programs\SevenZipPasswordHelper for
    your account only. No administrator rights are needed.
#>
param(
    [switch]$Uninstall
)

function Install-SevenZipPasswordHelper {
    param([switch]$Uninstall)

    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'   # much faster downloads in Windows PowerShell 5.1
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $repo    = 'nkd3v/7zip-password-helper'
    $name    = 'SevenZipPasswordHelper'
    $display = '7-Zip Password Helper'
    $dir     = Join-Path $env:LOCALAPPDATA "Programs\$name"
    $exe     = Join-Path $dir "$name.exe"

    function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color }

    if ($Uninstall) {
        if (Test-Path $exe) {
            Say "Starting the uninstaller..." Cyan
            Start-Process -FilePath $exe -ArgumentList '--uninstall' -Wait
        } else {
            Say "$display is not installed for this account." Yellow
        }
        return
    }

    # .NET Framework 4.8 ships with Windows 10 (1903 and later) and Windows 11.
    $ndp = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue
    if (-not $ndp -or $ndp.Release -lt 528040) {
        Say "$display needs .NET Framework 4.8, which is not installed." Red
        Say "Get it from https://dotnet.microsoft.com/download/dotnet-framework/net48 and run this again." Red
        return
    }

    Say "Checking the latest version of $display..." Cyan
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" `
        -Headers @{ 'User-Agent' = "$name-installer"; 'Accept' = 'application/vnd.github+json' }
    $latest = [version]($release.tag_name -replace '^[vV]', '')
    $asset = $release.assets | Where-Object { $_.name -eq "$name.exe" } | Select-Object -First 1
    if (-not $asset) { throw "The latest release ($($release.tag_name)) has no $name.exe." }

    $installed = $null
    if (Test-Path $exe) {
        try {
            $v = [version](Get-Item $exe).VersionInfo.FileVersion
            $installed = New-Object Version $v.Major, $v.Minor, ([Math]::Max(0, $v.Build))
        } catch {
            $installed = New-Object Version 0, 0, 0
        }
    }

    if ($installed -and $installed -ge $latest) {
        Say "$display $installed is already installed and up to date." Green
        Say "Opening it now. (It lives in the system tray.)"
        Start-Process -FilePath $exe
        return
    }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) "$name-$latest.exe"
    Say "Downloading version $latest..."
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $tmp -UseBasicParsing `
        -Headers @{ 'User-Agent' = "$name-installer" }

    # GitHub publishes a SHA-256 digest for each release file; check it when present.
    if ($asset.digest -and $asset.digest -match '^sha256:([0-9a-fA-F]{64})$') {
        $actual = (Get-FileHash -Algorithm SHA256 -Path $tmp).Hash
        if ($actual -ne $Matches[1].ToUpperInvariant()) {
            Remove-Item $tmp -Force
            throw "The download does not match GitHub's checksum. Nothing was changed."
        }
        Say "Checksum verified."
    }

    if ($installed) {
        Say "Updating from $installed to $latest..." Cyan
        # Ask the running copy (if any) to exit, and wait for it.
        Start-Process -FilePath $exe -ArgumentList '--quit' -Wait -WindowStyle Hidden
    } else {
        Say "Installing version $latest..." Cyan
    }

    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $moved = $false
    for ($i = 0; $i -lt 20 -and -not $moved; $i++) {
        try {
            Move-Item -LiteralPath $tmp -Destination $exe -Force
            $moved = $true
        } catch {
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $moved) { throw "Could not replace $exe. Close $display from its tray icon and try again." }
    Unblock-File -LiteralPath $exe -ErrorAction SilentlyContinue

    # Start menu shortcut, so the window can be opened like any other app.
    try {
        $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) "$display.lnk"
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($lnk)
        $shortcut.TargetPath = $exe
        $shortcut.WorkingDirectory = $dir
        $shortcut.Description = 'Offers your saved passwords when 7-Zip asks for one'
        $shortcut.Save()
    } catch {
        Say "Could not create the Start menu shortcut: $($_.Exception.Message)" Yellow
    }

    # The app registers itself to start at sign-in and in "Installed apps".
    $arg = if ($installed) { '--updated' } else { '--installed' }
    Start-Process -FilePath $exe -ArgumentList $arg

    Say ""
    if ($installed) {
        Say "$display was updated to $latest." Green
    } else {
        Say "$display $latest is installed and running in the system tray." Green
        Say "It starts automatically when you sign in. Open it from the tray icon or the Start menu"
        Say "to add passwords, change options, check for updates or exit."
    }
    Say "Run the same command again any time to update."
    Say "To uninstall, use Settings > Apps > Installed apps, or the Uninstall button in the app."
}

Install-SevenZipPasswordHelper -Uninstall:$Uninstall
