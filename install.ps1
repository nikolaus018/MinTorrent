# Builds MinTorrent and installs it for the current user (no admin rights needed).
$ErrorActionPreference = 'Stop'

$installDir = Join-Path $env:LOCALAPPDATA "Programs\MinTorrent"
$targetExe = Join-Path $installDir "MinTorrent.exe"

# 0. Make sure it isn't running, wipe the old program files (leftover runtime DLLs from a previous
#    build confuse the .NET host), then publish a self-contained build so no .NET install is needed.
#    User data lives in %LOCALAPPDATA%\MinTorrent, not here, so it is untouched.
Get-Process MinTorrent -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
if (Test-Path $installDir) { Remove-Item -Recurse -Force $installDir }
dotnet publish "$PSScriptRoot\MinTorrent.csproj" -c Release --self-contained true -o $installDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if (-not (Test-Path $targetExe)) { throw "Publish did not produce $targetExe" }

$wsh = New-Object -ComObject WScript.Shell
function New-Shortcut($path) {
    $s = $wsh.CreateShortcut($path)
    $s.TargetPath = $targetExe
    $s.WorkingDirectory = $installDir
    $s.Description = "Minimalistic WinUI 3 Torrent Client"
    $s.Save()
    Write-Host "Created shortcut: $path"
}

# 1. Start Menu and Desktop shortcuts
New-Shortcut (Join-Path ([Environment]::GetFolderPath('Programs')) "MinTorrent.lnk")
New-Shortcut (Join-Path ([Environment]::GetFolderPath('Desktop')) "MinTorrent.lnk")

# 2. Add to User PATH if not already present
$userPath = [Environment]::GetEnvironmentVariable('Path', [EnvironmentVariableTarget]::User)
if (($userPath -split ';') -notcontains $installDir) {
    [Environment]::SetEnvironmentVariable('Path', "$userPath;$installDir".TrimStart(';'), [EnvironmentVariableTarget]::User)
    Write-Host "Added MinTorrent to User PATH"
} else {
    Write-Host "MinTorrent already in User PATH"
}

Write-Host "Installed to $installDir"
