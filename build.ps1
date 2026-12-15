# Zostavenie RDP4me.exe
# Použitie:  .\build.ps1 -Server moj.server.sk:21950
param([string]$Server = "127.0.0.1:21950")
$ErrorActionPreference = "Stop"
dotnet build "$PSScriptRoot\src\RDP4me.csproj" -c Release -o "$PSScriptRoot\dist" --nologo "-p:RelayServer=$Server"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host ""
Write-Host "Hotovo: $PSScriptRoot\dist\RDP4me.exe  (server: $Server)" -ForegroundColor Green
