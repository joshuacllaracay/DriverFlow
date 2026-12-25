<#
Measures the published app: time to the first window, time to the first local results, memory after
repeated device checks, and idle CPU. It presses only "Check devices only", so it never searches online.
The app opens on screen for about a minute and adds "Device check" lines to its history.
#>
[CmdletBinding()]
param([string]$App, [int]$Starts = 5, [int]$Repeats = 10, [int]$IdleSeconds = 10)

$ErrorActionPreference = 'Stop'
if (-not $App) { $App = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\release\DriverFlow\DriverFlow.App.exe' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (Get-Process DriverFlow.App -ErrorAction SilentlyContinue) { throw 'Close DriverFlow first.' }
$log = Join-Path $env:TEMP "driverflow-perf-$PID.txt"
$env:DRIVERFLOW_PERF = $log

function Get-Marks { if (Test-Path $log) { @(Get-Content $log | ForEach-Object { $n, $t = $_ -split ' '; [pscustomobject]@{ Name = $n; At = [int]$t } }) } else { @() } }
function Wait-Mark([string]$Name, [int]$Count) {
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until) {
        $found = @(Get-Marks | Where-Object Name -eq $Name)
        if ($found.Count -ge $Count) { return $found[$Count - 1].At }
        Start-Sleep -Milliseconds 50
    }
    throw "The app did not report '$Name' in time."
}
function Find-Button($Process, [string]$Name) {
    $Process.Refresh()
    $window = [Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Invoke-DeviceCheck($Process, [int]$Number) {
    $until = (Get-Date).AddSeconds(10)
    do { $button = Find-Button $Process 'Check devices only'; Start-Sleep -Milliseconds 30 } until (($button -and $button.Current.IsEnabled) -or (Get-Date) -gt $until)
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    [void](Wait-Mark 'drawn-Finished' $Number)
    $start = Wait-Mark 'scan' $Number
    (Get-Marks | Where-Object { $_.Name -like 'drawn-*' -and $_.At -ge $start } | Select-Object -First 1).At - $start
}

$windows = @(); $rows = @(); $process = $null
try {
    for ($i = 1; $i -le $Starts; $i++) {
        Remove-Item $log -ErrorAction SilentlyContinue
        $process = Start-Process $App -PassThru
        $windows += Wait-Mark 'window' 1
        $rows += Invoke-DeviceCheck $process 1
        if ($i -lt $Starts) { [void]$process.CloseMainWindow(); [void]$process.WaitForExit(10000) }
    }
    $process.Refresh(); $before = $process.WorkingSet64
    $repeat = @(for ($n = 2; $n -le $Repeats + 1; $n++) { Invoke-DeviceCheck $process $n })
    # .NET keeps optimizing code in the background for a few seconds. That is not idle time.
    Start-Sleep -Seconds 12
    $process.Refresh(); $after = $process.WorkingSet64; $private = $process.PrivateMemorySize64; $handles = $process.HandleCount
    $cpu = $process.TotalProcessorTime
    Start-Sleep -Seconds $IdleSeconds
    $process.Refresh(); $busy = ($process.TotalProcessorTime - $cpu).TotalMilliseconds
    $battery = Get-CimInstance Win32_Battery
    [pscustomobject]@{
        'PC' = "$((Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()), $(if ($battery -and $battery.BatteryStatus -eq 1) { 'on battery' } else { 'on mains power' }), $((powercfg /getactivescheme) -replace '.*\((.*)\).*', '$1')"
        'First window, ms (each start)' = $windows -join ', '
        'First local results after pressing, ms (first check of each start)' = $rows -join ', '
        'Repeated checks in one session, ms' = $repeat -join ', '
        'Working set after 1 check, MB' = [math]::Round($before / 1MB)
        "Working set after $($Repeats + 1) checks, MB" = [math]::Round($after / 1MB)
        'Private memory, MB' = [math]::Round($private / 1MB)
        'Handles' = $handles
        "CPU time used in $IdleSeconds idle seconds, ms" = [math]::Round($busy)
    } | Format-List
}
finally {
    if ($process -and -not $process.HasExited) { [void]$process.CloseMainWindow(); [void]$process.WaitForExit(10000) }
    Remove-Item $log -ErrorAction SilentlyContinue
}
