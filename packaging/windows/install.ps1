<#
.SYNOPSIS
    Installs DataUi for the current user (no administrator rights needed): the app goes in
    %LOCALAPPDATA%\Programs\DataUi with a Start menu shortcut.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File install.ps1
    powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall
#>
param([switch] $Uninstall)

$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\DataUi'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'DataUi.lnk'

if ($Uninstall) {
    Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $shortcut -Force -ErrorAction SilentlyContinue
    Write-Host "DataUi removed. Your connections and history in $env:LOCALAPPDATA\DataUi were kept."
    return
}

New-Item -ItemType Directory -Force $target | Out-Null
$exe = Join-Path $target 'DataUi.exe'
Copy-Item (Join-Path $PSScriptRoot 'DataUi.exe') $exe -Force

# The download is marked as coming from the internet; the app is not signed, so clear the mark.
Unblock-File $exe

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $target
$link.Description = 'DataUi SQL client'
$link.Save()

Write-Host "DataUi installed. Start it from the Start menu, or run: $exe"
