# Finds the .NET SDK and keeps it to this folder. Without these settings the first run of an SDK adds a folder to the
# user's PATH, installs a localhost certificate and sends usage data to Microsoft.
$root = Split-Path $PSScriptRoot -Parent
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

# Prefer the project's own SDK, then an installed one.
$dotnet = Join-Path $root '.dotnet\dotnet.exe'
if (Test-Path $dotnet) { $env:DOTNET_ROOT = Split-Path $dotnet; $env:DOTNET_CLI_HOME = Join-Path $root '.dotnet\home' }
else { $dotnet = (Get-Command dotnet -ErrorAction Stop).Source }

function Invoke-Dotnet { & $dotnet @args; if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed with code $LASTEXITCODE." } }
