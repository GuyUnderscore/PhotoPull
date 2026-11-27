# Installs PhotoPull for this user: copies the app and adds a Start menu shortcut, then launches it.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'dist\PhotoPull.exe'
$dir = Join-Path $env:LOCALAPPDATA 'Programs\PhotoPull'
New-Item -ItemType Directory -Force $dir | Out-Null
Get-Process PhotoPull -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
Copy-Item $src (Join-Path $dir 'PhotoPull.exe') -Force

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'PhotoPull.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dir 'PhotoPull.exe'
$s.WorkingDirectory = $dir
$s.Description = 'Copy iPhone photos over USB'
$s.Save()

Start-Process (Join-Path $dir 'PhotoPull.exe')
"Installed. Search 'PhotoPull' in the Start menu."
