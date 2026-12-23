<#
.SYNOPSIS
  Checks DeskHub's two processes on real Windows. The tray process must never load WPF's renderer or
  Direct3D 9, and the window process, which does load them, must end when its windows are closed.
  Also checks that device.log says when DeskHub exited or crashed.
  NVIDIA Advanced Optimus refuses to switch GPUs while a process with Direct3D 9 is running.
  Needs an interactive desktop, no other DeskHub running, and none installed.
#>
param(
    [Parameter(Mandatory)] [string] $Exe,
    # Where to save pictures of the desktop.
    [string] $ScreenshotDir
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -Namespace Check -Name Win32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.IntPtr extra);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint processId);
'@
# PresentationNative isn't listed: WPF's message loop (Dispatcher) uses it, and it doesn't draw or load Direct3D.
$rendererPattern = '^(d3d9|wpfgfx|PresentationCore|PresentationFramework|DirectWriteForwarder)'

function Wait-For([string] $what, [scriptblock] $condition, [int] $seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 50
    }
    throw "Timed out after ${seconds}s waiting for $what."
}

function Get-DeskHub { @(Get-Process DeskHub -ErrorAction SilentlyContinue | Where-Object { -not $_.HasExited }) }

function Get-WindowProcess {
    $commandLines = Get-CimInstance Win32_Process -Filter "Name='DeskHub.exe'"
    $id = ($commandLines | Where-Object CommandLine -match '--window=').ProcessId
    if ($id) { Get-Process -Id $id -ErrorAction SilentlyContinue }
}

function Get-ForegroundProcessId {
    $id = [uint32]0
    $null = [Check.Win32]::GetWindowThreadProcessId([Check.Win32]::GetForegroundWindow(), [ref] $id)
    $id
}

function Show-State([string] $label, $process) {
    $process.Refresh()
    $renderer = @($process.Modules | ForEach-Object ModuleName | Where-Object { $_ -match $rendererPattern } | Sort-Object -Unique)
    $list = if ($renderer) { $renderer -join ', ' } else { 'none' }
    Write-Host ('{0,-42} private {1,6:F1} MB   working set {2,6:F1} MB   modules {3,3}   renderer: {4}' -f
        $label, ($process.PrivateMemorySize64 / 1MB), ($process.WorkingSet64 / 1MB), $process.Modules.Count, $list)
    , $renderer
}

function Assert-TrayClean([string] $label) {
    if ($tray.HasExited) { throw "The tray process is gone: $label" }
    $renderer = Show-State "Tray process, $label" $tray
    if ($renderer.Count) { throw "The tray process loaded $($renderer -join ', ')" }
}

function Save-Screenshot([string] $name) {
    if (-not $ScreenshotDir) { return }
    $null = New-Item -ItemType Directory -Force $ScreenshotDir
    $picture = [Drawing.Bitmap]::new(1920, 1080)
    $graphics = [Drawing.Graphics]::FromImage($picture)
    $graphics.CopyFromScreen(0, 0, 0, 0, $picture.Size)
    $picture.Save((Join-Path $ScreenshotDir "$name.png"))
    $graphics.Dispose(); $picture.Dispose()
}

function Send-Keys([byte[]] $keys) {
    foreach ($key in $keys) { [Check.Win32]::keybd_event($key, 0, 0, [IntPtr]::Zero) }
    [Array]::Reverse($keys)
    foreach ($key in $keys) { [Check.Win32]::keybd_event($key, 0, 2, [IntPtr]::Zero) }
}

# Ctrl+Alt+Q, set as the quick panel's hotkey below.
function Send-Hotkey { Send-Keys 0x11, 0x12, 0x51 }

function Find-Control($window, [string] $id) {
    # Not named $condition, which Wait-For has its own of.
    $byId = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $root = [Windows.Automation.AutomationElement]::FromHandle($window.MainWindowHandle)
    Wait-For "control $id" { $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $byId) } 10
}

function Open-WindowFromSecondCopy {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $null = Start-Process $Exe -PassThru
    $window = Wait-For 'the window' { Get-WindowProcess | Where-Object { $_.MainWindowHandle -ne 0 } }
    Write-Host "Window visible $($watch.ElapsedMilliseconds) ms after starting a second copy."
    $window
}

function Assert-Logged([string] $pattern, [int] $seconds = 15) {
    $null = Wait-For "the log to say '$pattern'" { Select-String -Path $log -Pattern $pattern -Quiet } $seconds
}

function Invoke-Crash([string] $kind) {
    $crashing = Start-Process $Exe -ArgumentList '--tray', "--crash-test=$kind" -PassThru
    $null = $crashing.Handle
    if (-not $crashing.WaitForExit(30000)) { throw "The $kind crash didn't end the process." }
    Write-Host ('Crash by {0}: exit code 0x{1:X8}' -f $kind, $crashing.ExitCode)
}

if (Get-DeskHub) { throw 'DeskHub is already running.' }
$dir = Join-Path ([IO.Path]::GetTempPath()) "deskhub-check-$([Guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory $dir
$settingsFile = Join-Path $dir 'settings.json'
$log = Join-Path $dir 'device.log'
# The profile matches this very script, so DeskHub shows a toast a few seconds after starting.
@{
    Devices = @(@{ Id = 'bt:check'; Kind = 'GenericBluetooth'; ModelId = 'generic-bt'; DisplayName = 'Speaker'; BluetoothAddress = 1 })
    AutoCheckUpdates = $false
    LeftClickOpensFlyout = $false
    FlyoutToggleHotkey = @{ Modifiers = 3; VirtualKey = 0x51 }
    Profiles = @(
        @{ Id = 'check'; Name = 'Check'; ProcessName = 'pwsh'; TriggerMode = 'WhileRunning'; MouseDpi = 800 }
        @{ Id = 'focus'; Name = 'Focus'; ProcessName = 'charmap'; TriggerMode = 'WhileFocused'; MouseDpi = 800 }
    )
} | ConvertTo-Json -Depth 5 | Set-Content $settingsFile
$env:DESKHUB_DATA_DIR = $dir

try {
    $tray = Start-Process $Exe -ArgumentList '--tray' -PassThru
    $null = Wait-For 'the toast' { (Test-Path $log) -and (Select-String -Path $log -Pattern 'Auto-profile activated' -Quiet) }
    Start-Sleep -Seconds 1
    Assert-TrayClean 'showing a toast'

    # Stands in for a game with a profile that is active while the game has the focus.
    $game = Start-Process charmap -PassThru
    $null = Wait-For 'the focus profile' { Select-String -Path $log -Pattern 'activated: Focus' -Quiet }

    # The quick panel, opened and closed by its hotkey.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Send-Hotkey
    $panel = Wait-For 'the quick panel to take the focus' {
        $p = Get-WindowProcess
        if ($p -and (Get-ForegroundProcessId) -eq $p.Id) { $p }
    }
    Write-Host "Quick panel has the focus $($watch.ElapsedMilliseconds) ms after its hotkey."
    Start-Sleep -Seconds 1
    Save-Screenshot 'real-quick-panel'
    $renderer = Show-State 'Window process, quick panel open' $panel
    # Proves that this check can see the renderer at all.
    if (-not ($renderer -match '^wpfgfx')) { throw "Expected the window process to load WPF, but found: $renderer" }
    Assert-TrayClean 'quick panel open'
    if (Select-String -Path $log -Pattern 'reverted: Focus' -Quiet) { throw 'Opening the quick panel switched off the profile.' }
    Send-Hotkey
    if (-not $panel.WaitForExit(12000)) { throw 'The window process kept running after the quick panel closed.' }
    Assert-TrayClean 'quick panel closed'
    $game | Stop-Process

    # The main window, opened by starting DeskHub again.
    $window = Open-WindowFromSecondCopy
    Start-Sleep -Seconds 2
    Save-Screenshot 'real-main-window'
    $null = Show-State 'Window process, main window open' $window
    Assert-TrayClean 'main window open'

    # What is changed in the window must reach the file, which only the tray process writes.
    (Find-Control $window 'NavSettingsButton').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    # A key press, because TogglePattern changes the check box without raising the Click that saves it.
    (Find-Control $window 'LeftClickFlyoutCheck').SetFocus()
    Send-Keys 0x20
    $null = Wait-For 'the changed setting' { (Get-Content $settingsFile -Raw | ConvertFrom-Json).LeftClickOpensFlyout } 5
    $saved = Get-Content $settingsFile -Raw | ConvertFrom-Json
    if ($saved.Devices[0].DisplayName -ne 'Speaker' -or $saved.Profiles[0].Id -ne 'check') { throw 'Saving lost other settings.' }

    $null = $window.CloseMainWindow()
    if (-not $window.WaitForExit(6000)) { throw 'The window process kept running after its window closed.' }
    Start-Sleep -Seconds 4
    Assert-TrayClean 'main window closed'

    # Losing the window process, here by force, must not disturb the tray process.
    $window = Open-WindowFromSecondCopy
    Stop-Process -Id $window.Id -Force
    $window.WaitForExit()
    $window = Open-WindowFromSecondCopy

    # An update asks the tray process to exit. Both must be gone, because they run from the file it replaces.
    $null = [Threading.EventWaitHandle]::OpenExisting('Local\DeskHub.Exit').Set()
    if (-not $tray.WaitForExit(10000)) { throw 'The tray process did not exit.' }
    if (Get-DeskHub) { throw 'The window process outlived the tray process.' }

    $errors = Select-String -Path $log -Pattern 'Unhandled|failed|ending it'
    if ($errors) { throw "DeskHub logged errors:`n$($errors -join "`n")" }
    Write-Host 'OK: only the window process loads WPF and Direct3D 9, and it leaves when its windows close.'

    # The log must say how DeskHub ended: by exiting, by a bug of its own, or by a crash that only Windows saw.
    Assert-Logged 'The window process ended unexpectedly'
    Assert-Logged 'DeskHub exited\.'
    if (Select-String -Path $log -Pattern 'ended without exiting' -Quiet) { throw 'A normal exit was logged as a crash.' }

    Invoke-Crash 'exception'
    Assert-Logged 'DeskHub crashed: unhandled exception in the tray process, thread Crash test: System.InvalidOperationException'
    Invoke-Crash 'native'
    if (Select-String -Path $log -Pattern 'ended without exiting' -Quiet) { throw 'A crash that was logged was reported again.' }
    $tray = Start-Process $Exe -ArgumentList '--tray' -PassThru
    Assert-Logged 'ended without exiting'
    # DeskHub was started again right away, so Windows' own record may still be on its way.
    Assert-Logged 'Windows recorded a crash at .+: exception 0x' 40
    Assert-TrayClean 'after looking up a crash'
    $null = [Threading.EventWaitHandle]::OpenExisting('Local\DeskHub.Exit').Set()
    if (-not $tray.WaitForExit(10000)) { throw 'The tray process did not exit after looking up a crash.' }
    Write-Host 'OK: exits and crashes are in the log.'
}
finally {
    Get-DeskHub | Stop-Process -Force
    if ($game -and -not $game.HasExited) { $game | Stop-Process }
    Get-ChildItem $dir -Filter *.log | ForEach-Object { Write-Host "=== $($_.Name) ==="; Get-Content $_.FullName }
}
