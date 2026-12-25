<# Builds DriverFlow in Release and runs every test. Nothing here elevates, searches online or changes a driver. #>
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dotnet-env.ps1')
Push-Location $root
try {
    Invoke-Dotnet restore DriverFlow.sln --locked-mode -v quiet
    Invoke-Dotnet build DriverFlow.sln -c Release --no-restore -v quiet
    Invoke-Dotnet test DriverFlow.sln -c Release --no-build
}
finally { Pop-Location }
