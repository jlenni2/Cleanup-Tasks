param(
    [string]$Configuration = "Release",
    [string]$AutoCADManagedDir = "C:\Program Files\Autodesk\AutoCAD 2025"
)

$ErrorActionPreference = "Stop"

dotnet build "$PSScriptRoot\MLRepairClassificationV1.csproj" `
    --configuration $Configuration `
    -p:AutoCADManagedDir="$AutoCADManagedDir"

Write-Host ""
Write-Host "Build complete. NETLOAD this file:"
Write-Host "$PSScriptRoot\bin\$Configuration\net8.0-windows\MLRepairClassificationV1.dll"
