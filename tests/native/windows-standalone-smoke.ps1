<#
Smoke test of a published Windows application (dotnative publish windows).

Starts the executable on its own: no DevHost, no preview token, no socket. With
-Counter it drives Samples/Counter through UI Automation (the same tree a screen
reader uses) and checks the labels the C# state produces. Then it closes the
window and requires exit code 0. Needs an interactive desktop session.
#>
param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$Title,
    [switch]$Counter,
    [switch]$Studio,
    [ValidateSet('Keyboard', 'Automation')][string]$StudioCancel,
    [switch]$Flow,
    [switch]$SelfExtracting,
    [switch]$VisibleFrame,
    [string[]]$ExpectText = @(),
    # Controls to invoke after the expected text appeared, then text that must follow.
    [string[]]$Tap = @(),
    [string[]]$ExpectAfter = @(),
    [string[]]$ExpectOutput = @(),
    # Environment for the application only, as NAME=VALUE (renderer self-tests).
    [string[]]$Environment = @(),
    [int]$TimeoutSeconds = 60
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$Executable = [IO.Path]::GetFullPath($Executable)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
Remove-Item "$OutputDirectory\PASS.txt","$OutputDirectory\FAIL.txt","$OutputDirectory\failure.png" -ErrorAction SilentlyContinue

function Await([string]$reason, [scriptblock]$check, [int]$timeout = $TimeoutSeconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeout)
    do {
        $value = & $check
        if ($value) { return $value }
        if ($script:process.HasExited) { throw "${reason}: the application exited with $($script:process.ExitCode)" }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $reason"
}
function Named([string]$name) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    # Cancel replaces the entire editor subtree. Reacquire the XAML island
    # before checking the retained duration, just as for action peers.
    try {
        $root = [Windows.Automation.AutomationElement]::FromHandle($script:windowHandle)
        if ($root.Current.ProcessId -eq $script:process.Id) {
            return $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        }
    } catch [Windows.Automation.ElementNotAvailableException] { return }
}
function Text([string]$name) { Await "missing UI Automation element '$name'" { Named $name } | Out-Null }
function ReadSavedSource([string]$path) {
    # Save replaces the file. Never hold a handle that prevents the rename.
    try {
        $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
        try {
            $reader = [IO.StreamReader]::new($stream)
            try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
    } catch [IO.IOException] {
        # A transient exclusive lock is expected during Save. Await retries.
        return ''
    }
}
function Invoke([string]$name) {
    $handle = [IntPtr]$script:window.Current.NativeWindowHandle
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $invokable = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsInvokePatternAvailableProperty, $true)
    $direct = [Windows.Automation.AndCondition]::new($named, $invokable)
    $scope = [Windows.Automation.TreeScope]::Descendants
    $pattern = Await "no invokable UI Automation element '$name'" {
        try {
            # Maximizing can recreate the XAML island. Resolve from the same
            # HWND on each poll and prefer a named peer with InvokePattern.
            $root = [Windows.Automation.AutomationElement]::FromHandle($handle)
            if ($root.Current.ProcessId -ne $script:process.Id) { return }
            $button = $root.FindFirst($scope, $direct)
            $found = $null
            if ($button -and $button.Current.IsEnabled -and
                $button.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$found)) {
                return $found
            }
            # TextBlock captions can be nested in raw template presenters.
            foreach ($element in $root.FindAll($scope, $named)) {
                if ($element.Current.ControlType -ne [Windows.Automation.ControlType]::Text) { continue }
                $candidate = $element
                for ($depth = 0; $depth -lt 12; $depth++) {
                    $candidate = [Windows.Automation.TreeWalker]::RawViewWalker.GetParent($candidate)
                    if (!$candidate -or $candidate.Current.ProcessId -ne $script:process.Id) { break }
                    if ($candidate.Current.ControlType -ne [Windows.Automation.ControlType]::Button) { continue }
                    if ($candidate.Current.Name -and $candidate.Current.Name -ne $name) { break }
                    $found = $null
                    if ($candidate.Current.IsEnabled -and
                        $candidate.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$found)) {
                        return $found
                    }
                    break
                }
            }
        } catch [Windows.Automation.ElementNotAvailableException] { return }
    }
    # Never retry an action that may already have been dispatched.
    $pattern.Invoke()
}
# UI Automation includes the invisible resize border. Use the DWM frame
# when capturing a sample so the desktop behind it stays out of the PNG.
if ($VisibleFrame) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class WindowCapture {
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, [Out] int[] rect, int bytes);
}
"@
}
function Screenshot([string]$name) {
    try {
        $r = $script:window.Current.BoundingRectangle
        if ($VisibleFrame) {
            $bounds = New-Object 'int[]' 4
            $handle = [IntPtr]$script:window.Current.NativeWindowHandle
            $result = [WindowCapture]::DwmGetWindowAttribute($handle, 9, $bounds, 16)
            if ($result -ne 0) { throw "Could not get frame bounds: $result" }
            $r = [Drawing.Rectangle]::FromLTRB($bounds[0], $bounds[1], $bounds[2], $bounds[3])
        }
        if ($r.Width -lt 1 -or $r.Height -lt 1) { return }
        $bitmap = New-Object Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $OutputDirectory $name), [Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
    } catch { Write-Output "Screenshot $name skipped: $_" }
}

# A published application must not depend on (or accept) preview transport state.
$saved = @{}
foreach ($name in 'DOTNATIVE_PREVIEW_TOKEN','DOTNATIVE_PREVIEW_PORT','DOTNATIVE_PREVIEW_PORT_FILE') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $null)
}
foreach ($pair in $Environment) {
    $name, $value = $pair.Split('=', 2)
    $saved[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $value)
}
$process = $null
$launcher = $null
$window = $null
try {
    $process = Start-Process $Executable -WorkingDirectory (Split-Path $Executable) -PassThru `
        -RedirectStandardOutput "$OutputDirectory\application.log" -RedirectStandardError "$OutputDirectory\application.err"
    # Windows PowerShell only reports ExitCode for a process whose handle it holds.
    $null = $process.Handle
    if ($SelfExtracting) {
        $launcher = $process
        $child = Await "launcher did not start the extracted app" {
            Get-CimInstance Win32_Process -Filter "ParentProcessId=$($launcher.Id)" |
                Where-Object { $_.Name -eq (Split-Path $Executable -Leaf) } | Select-Object -First 1
        }
        $process = Get-Process -Id $child.ProcessId
        $null = $process.Handle
    }
    $window = Await "no top-level window titled '$Title'" {
        $condition = New-Object Windows.Automation.AndCondition(
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)),
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Title)))
        [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
    }
    $script:windowHandle = [IntPtr]$window.Current.NativeWindowHandle
    foreach ($expected in $ExpectText) { Text $expected }
    if ($Flow) {
        $pattern = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
        if ($pattern.Current.CanMaximize) { $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized) }
        Text 'FNI destination'
        Invoke '+'
        Start-Sleep -Milliseconds 300
        Screenshot 'zoom.png'
        Invoke 'Fit'
        Start-Sleep -Milliseconds 300
        Screenshot 'board.png'
        Invoke 'Preview'
        Start-Sleep -Milliseconds 350
        Screenshot 'source.png'
        Invoke 'Replay'
        Text 'Back'
        Start-Sleep -Milliseconds 1100
        Screenshot 'popup.png'
        Invoke 'Close editor'
        Text 'Pending C#'
        Invoke 'Review'
        Text 'Save file'
        Screenshot 'changes.png'
        Invoke 'Save file'
        $source = Join-Path $env:DOTNATIVE_STUDIO_OPEN $env:DOTNATIVE_STUDIO_FILE
        Await "Flow did not save the action" {
            $contents = ReadSavedSource $source
            -not $contents.Contains('new GameSavedPopup') -and $contents.Contains('QueueRefresh(saved.Id, false);')
        } | Out-Null
    } elseif ($StudioCancel) {
        $pattern = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
        if ($pattern.Current.CanMaximize) { $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized) }
        $source = Join-Path $env:DOTNATIVE_STUDIO_OPEN $env:DOTNATIVE_STUDIO_FILE
        $original = ReadSavedSource $source
        Text 'Ease out'
        Invoke '+'
        Text '310 ms'
        if ($StudioCancel -eq 'Keyboard') {
            [Windows.Forms.SendKeys]::SendWait('%{F4}')
        } else {
            $pattern.Close()
        }
        Text 'Save changes before closing Studio?'
        Screenshot 'close-prompt.png'
        if ($StudioCancel -eq 'Keyboard') {
            [Windows.Forms.SendKeys]::SendWait('{ESC}')
        } else {
            Invoke 'Cancel'
        }
        # Let the native window finish processing dismissal and restore its
        # accelerator menu before dispatching the independent save command.
        $pattern.WaitForInputIdle(5000) | Out-Null
        Start-Sleep -Milliseconds 350
        if ((ReadSavedSource $source) -cne $original) { throw 'Cancel wrote the file' }
        [Windows.Forms.SendKeys]::SendWait('^s')
        Await 'Ctrl+S did not save the retained edit after Cancel' {
            (ReadSavedSource $source).Contains('FromMilliseconds(310)')
        } | Out-Null
        Screenshot 'cancel-saved.png'
        if ($StudioCancel -eq 'Automation') {
            Text '310 ms'
            Invoke 'Live'
            Text 'FNI offline preview'
            # Live runs the preview in a child process. Leave it like a user
            # would, so the single-process check below also proves it stopped.
            Invoke 'Curve'
            Text 'Live'
            Await 'the live preview kept running after returning to the curve' {
                -not (Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" |
                    Where-Object { !$_.CreationDate -or $_.CreationDate -ge $process.StartTime })
            } 15 | Out-Null
        }
    } elseif ($Studio) {
        $pattern = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
        if ($pattern.Current.CanMaximize) { $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized) }
        Text 'Ease out'
        Start-Sleep -Milliseconds 500
        Screenshot 'started.png'
        Invoke 'Ease out'
        Text 'Review'
        Invoke '+'
        Text '310 ms'
        Invoke 'Live'
        Text 'FNI offline preview'
        Invoke 'Add key'
        Text 'Remove key'
        Start-Sleep -Milliseconds 350
        Screenshot 'timeline.png'
        Invoke 'Play'
        Start-Sleep -Milliseconds 700
        Screenshot 'curve.png'
        Invoke 'Review'
        Text 'Save file'
        Start-Sleep -Milliseconds 250
        Screenshot 'review.png'
        Invoke 'Save file'
        # The review closes by replacing the editor subtree. Check the actual
        # write instead of waiting on automation peers that can be stale.
        $source = Join-Path $env:DOTNATIVE_STUDIO_OPEN $env:DOTNATIVE_STUDIO_FILE
        Await "Studio did not save the revised FNI animation" {
            $contents = ReadSavedSource $source
            $contents.Contains('FromMilliseconds(310)') -and
                $contents.Contains('global::DotNative.Easings.EaseOut') -and
                $contents.Contains('lifetime.Token')
        } | Out-Null
        Start-Sleep -Milliseconds 300
        Screenshot 'saved.png'
        [Windows.Forms.SendKeys]::SendWait('^n')
        Text 'Application ID'
        Screenshot 'new-project.png'
    } elseif ($Counter) {
        Text 'Count: 0'
        Screenshot 'started.png'
        foreach ($count in 1..3) { Invoke 'Increment'; Text "Count: $count" }
        Screenshot 'incremented.png'
        Invoke 'Reset'
        Text 'Count: 0'
    } else {
        Start-Sleep -Milliseconds 500
        Screenshot 'started.png'
    }
    foreach ($name in $Tap) { Invoke $name }
    foreach ($expected in $ExpectAfter) { Text $expected }
    if ($Tap.Count -gt 0) { Start-Sleep -Milliseconds 300; Screenshot 'tapped.png' }
    foreach ($expected in $ExpectOutput) {
        Await "the application did not print '$expected'" {
            $text = Get-Content "$OutputDirectory\application.log" -Raw -ErrorAction SilentlyContinue
            $text -and $text.Contains($expected)
        } | Out-Null
    }
    # One process, no helpers: the managed application and the renderer share it.
    # A long-lived build worker can retain a parent PID that Windows
    # subsequently reused for this application. Compare creation times too.
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)" |
        Where-Object { !$_.CreationDate -or $_.CreationDate -ge $process.StartTime })
    if ($children.Count -ne 0) { throw "The application started child processes: $($children.Name -join ', ')" }
    $listeners = @(Get-NetTCPConnection -State Listen -OwningProcess $process.Id -ErrorAction SilentlyContinue)
    if ($listeners.Count -ne 0) { throw "The application listens on TCP port(s) $($listeners.LocalPort -join ', ')" }
    # Close like a user would; the session must dispose and the process exit cleanly.
    $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    if (-not $process.WaitForExit(15000)) { throw 'The application did not exit after its window closed' }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "Exit code $($process.ExitCode) after closing the window" }
    $summary = "PASS published $(Split-Path $Executable -Leaf): window '$Title'"
    if ($Counter) { $summary += ', Increment x3 and Reset through UI Automation' }
    foreach ($expected in $ExpectText) { $summary += ", element '$expected'" }
    foreach ($name in $Tap) { $summary += ", invoked '$name'" }
    foreach ($expected in $ExpectAfter) { $summary += ", then element '$expected'" }
    foreach ($expected in $ExpectOutput) { $summary += ", output '$expected'" }
    if ($SelfExtracting) {
        if (-not $launcher.WaitForExit(15000) -or $launcher.ExitCode -ne 0) { throw 'Launcher did not exit cleanly' }
        $summary += ', extracted application and launcher exited cleanly'
    } else {
        $summary += ', single process without TCP listener, clean exit on close'
    }
    $summary | Set-Content "$OutputDirectory\PASS.txt"
    Write-Output $summary
}
catch {
    if ($window) { Screenshot 'failure.png' }
    if ($StudioCancel -and $window) {
        try {
            $root = [Windows.Automation.AutomationElement]::FromHandle($script:windowHandle)
            $root.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object { "$($_.Current.ControlType.ProgrammaticName) $($_.Current.Name)" } |
                Set-Content "$OutputDirectory\automation.txt"
        } catch { Write-Warning "Could not capture UI Automation tree" }
    }
    $log = Get-Content "$OutputDirectory\application.log","$OutputDirectory\application.err" -Raw -ErrorAction SilentlyContinue
    "$_`n`n$log" | Set-Content "$OutputDirectory\FAIL.txt"
    Write-Error "$_`n$log"
    exit 1
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ($process -and -not $process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
}
