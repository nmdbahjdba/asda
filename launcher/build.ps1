# Builds the launcher into launcher\dist (needs the .NET 8 SDK; the WebView2 runtime comes with
# Windows 11). -Shortcut puts "VIctory NVIDIA" on the desktop.
param([switch]$Shortcut)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet publish VictoryLauncher.csproj -c Release -o dist --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    $exe = Join-Path $PSScriptRoot 'dist\VIctoryLauncher.exe'
    Write-Host "Launcher: $exe"
    if ($Shortcut) {
        $desk = [Environment]::GetFolderPath('Desktop')
        $s = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $desk 'VIctory NVIDIA.lnk'))
        $s.TargetPath = $exe; $s.WorkingDirectory = Split-Path $exe; $s.IconLocation = "$exe,0"
        $s.Save()
        Write-Host 'Shortcut "VIctory NVIDIA" on the desktop.'
    }
}
finally { Pop-Location }
