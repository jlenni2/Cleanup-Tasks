# Builds MLRepairClassificationV1 for one AutoCAD/Civil 3D version.
#   .\build.ps1                          -> 2025, Release
#   .\build.ps1 -AcadVersion 2027
#   .\build.ps1 -AcadVersion 2025 -AutoCADManagedDir "D:\Autodesk\AutoCAD 2025"

param(
    [string]$Configuration = "Release",
    # EDU: ValidateSet makes PowerShell reject anything not in the list before the script runs,
    # so a typo like 2072 fails immediately instead of producing a confusing build error.
    [ValidateSet("2025", "2026", "2027")]
    [string]$AcadVersion = "2025",
    # Empty = let the .csproj use "C:\Program Files\Autodesk\AutoCAD <version>".
    [string]$AutoCADManagedDir = ""
)

$ErrorActionPreference = "Stop"

$buildArgs = @(
    "build", "$PSScriptRoot\MLRepairClassificationV1.csproj",
    "--configuration", $Configuration,
    "-p:AcadVersion=$AcadVersion"
)
if ($AutoCADManagedDir) {
    $buildArgs += "-p:AutoCADManagedDir=$AutoCADManagedDir"
}

# EDU: "& cmd @array" runs a command with each array item as a separate argument ("splatting"),
# which keeps paths with spaces intact without manual quoting.
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

Write-Host ""
Write-Host "Build complete. NETLOAD this file in ${AcadVersion}:"
Write-Host "$PSScriptRoot\bin\$Configuration\$AcadVersion\MLRepairClassificationV1.dll"
