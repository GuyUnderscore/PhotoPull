# Installs PhotoPull for every user on this PC: copies it to Program Files and adds a Start menu shortcut
# for all users (one admin prompt), removes the older per-user copy, then launches it.
param([switch]$Elevated)
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'dist\PhotoPull.exe'
$dir = Join-Path $env:ProgramFiles 'PhotoPull'
$exe = Join-Path $dir 'PhotoPull.exe'

function Install-AllUsers {
    Get-Process PhotoPull -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item $src $exe -Force
    $lnk = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'PhotoPull.lnk'
    $s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $dir
    $s.Description = 'Copy iPhone photos over USB'
    $s.Save()
}

if ($Elevated) { Install-AllUsers; exit 0 }   # the admin copy of this script only installs

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if ($admin) {
    Install-AllUsers
} else {
    Get-Process PhotoPull -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
    if ($p.ExitCode -ne 0) { throw "Install didn't finish (exit code $($p.ExitCode))." }
}

# The older version installed only for this user; remove it so there aren't two shortcuts.
$old = Join-Path $env:LOCALAPPDATA 'Programs\PhotoPull'
$oldLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'PhotoPull.lnk'
if (Test-Path $oldLnk) { Remove-Item $oldLnk -Force }
if (Test-Path (Join-Path $old 'PhotoPull.exe')) { Remove-Item (Join-Path $old 'PhotoPull.exe') -Force }
if ((Test-Path $old) -and -not (Get-ChildItem $old)) { Remove-Item $old -Force }

Start-Process $exe
"Installed for all users. Search 'PhotoPull' in the Start menu on any account."
