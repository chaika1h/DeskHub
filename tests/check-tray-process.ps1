<#
.SYNOPSIS
  Checks on real Windows that DeskHub's tray process never loads WPF's renderer or Direct3D 9,
  including after showing a toast and after its window was opened and closed again.
  NVIDIA Advanced Optimus refuses to switch GPUs while a process with Direct3D 9 is running.
  Needs an interactive desktop, no other DeskHub running, and none installed.
#>
param(
    [Parameter(Mandatory)] [string] $Exe,
    # An older DeskHub to list for comparison. It isn't expected to pass.
    [string] $CompareWith
)
$ErrorActionPreference = 'Stop'
# PresentationNative isn't listed: WPF's message loop (Dispatcher) uses it, and it doesn't draw or load Direct3D.
$rendererPattern = '^(d3d9|wpfgfx|PresentationCore|PresentationFramework|DirectWriteForwarder)'

function New-DataDir([string] $name) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) "deskhub-$name-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $dir | Out-Null
    # The profile matches this very script, so DeskHub shows a toast a few seconds after starting.
    @{
        Devices = @(); AutoCheckUpdates = $false
        Profiles = @(@{ Id = 'check'; Name = 'Check'; ProcessName = 'pwsh'; TriggerMode = 'WhileRunning'; MouseDpi = 800 })
    } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'settings.json')
    $env:DESKHUB_DATA_DIR = $dir
    $dir
}

function Wait-For([string] $what, [scriptblock] $condition, [int] $seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out after ${seconds}s waiting for $what."
}

function Get-DeskHub { @(Get-Process DeskHub -ErrorAction SilentlyContinue | Where-Object { -not $_.HasExited }) }

function Show-State([string] $label, $process) {
    $process.Refresh()
    $renderer = @($process.Modules | ForEach-Object ModuleName | Where-Object { $_ -match $rendererPattern } | Sort-Object -Unique)
    $list = if ($renderer) { $renderer -join ', ' } else { 'none' }
    Write-Host ('{0,-42} private {1,6:F1} MB   working set {2,6:F1} MB   modules {3,3}   renderer: {4}' -f
        $label, ($process.PrivateMemorySize64 / 1MB), ($process.WorkingSet64 / 1MB), $process.Modules.Count, $list)
    , $renderer
}

function Assert-Clean([string] $label, $process) {
    $renderer = Show-State $label $process
    if ($renderer.Count) { throw "$label loaded $($renderer -join ', ')" }
}

if (Get-DeskHub) { throw 'DeskHub is already running.' }
$dir = $null
try {
    if ($CompareWith) {
        $null = New-DataDir 'old'
        $old = Start-Process $CompareWith -ArgumentList '--tray' -PassThru
        Start-Sleep -Seconds 14
        $null = Show-State 'Older DeskHub in the tray' $old
        Stop-Process -Id $old.Id -Force
        $old.WaitForExit()
    }

    $dir = New-DataDir 'new'
    $log = Join-Path $dir 'device.log'
    $tray = Start-Process $Exe -ArgumentList '--tray' -PassThru
    $null = Wait-For 'the toast' { (Test-Path $log) -and (Select-String -Path $log -Pattern 'Auto-profile activated' -Quiet) }
    Start-Sleep -Seconds 1
    Assert-Clean 'Tray, while showing a toast' $tray
    Start-Sleep -Seconds 12
    Assert-Clean 'Tray, idle' $tray

    # A second copy asks the running one to open its window.
    $asking = Start-Process $Exe -PassThru
    $windowed = Wait-For 'the window' { Get-DeskHub | Where-Object { $_.Id -notin $tray.Id, $asking.Id -and $_.MainWindowHandle -ne 0 } }
    if (-not $tray.WaitForExit(15000)) { throw 'The tray process kept running next to the window.' }
    Start-Sleep -Seconds 3
    $renderer = Show-State 'Window open' $windowed
    # Proves that this check can see the renderer at all.
    if (-not ($renderer -match '^wpfgfx')) { throw "Expected the windowed process to load WPF, but found: $renderer" }

    if (-not $windowed.CloseMainWindow()) { throw 'Could not close the window.' }
    if (-not $windowed.WaitForExit(15000)) { throw 'The windowed process kept running after its window closed.' }
    $back = Wait-For 'the tray process to return' { $p = Get-DeskHub; if ($p.Count -eq 1) { $p[0] } }
    Start-Sleep -Seconds 12
    Assert-Clean 'Tray, after closing the window' $back

    $errors = Select-String -Path $log -Pattern 'Unhandled'
    if ($errors) { throw "DeskHub logged errors:`n$($errors -join "`n")" }
    Write-Host 'OK: the tray process stays free of WPF and Direct3D 9.'
}
finally {
    Get-DeskHub | Stop-Process -Force
    if ($dir) {
        Get-ChildItem $dir -Filter *.log | ForEach-Object { Write-Host "=== $($_.Name) ==="; Get-Content $_.FullName }
    }
}
