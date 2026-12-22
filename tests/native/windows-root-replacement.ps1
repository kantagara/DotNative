<#
Replaces the whole root of a published RootReplacementApp through UI Automation
and requires the complete tree after every switch, from this client and from a
client that starts afterwards. Then it scrolls a virtual list down and back and
requires every realized row in item order, without unnamed groups. A focused
control must keep the keyboard while its siblings move. Needs an interactive
desktop session.
#>
param(
    [Parameter(Mandatory=$true, ParameterSetName='Run')][string]$Executable,
    [Parameter(Mandatory=$true, ParameterSetName='Run')][string]$OutputDirectory,
    [Parameter(ParameterSetName='Run')][ValidateRange(1, 100)][int]$Rounds = 8,
    # A second process reads the same window, as a newly started screen reader does.
    [Parameter(Mandatory=$true, ParameterSetName='Inspect')][long]$InspectWindow
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Wheel {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, int data, UIntPtr extra);
}
'@
# The view screen readers use. The raw view adds the hidden measuring controls.
$walker = [Windows.Automation.TreeWalker]::ControlViewWalker

# Walk siblings and children like a screen reader. FindFirst can hide where a
# broken parent or sibling link cuts the tree short.
function Read-Tree([long]$handle) {
    $lines = New-Object Collections.Generic.List[string]
    function Visit($element, [int]$depth) {
        if ($depth -gt 40 -or $lines.Count -gt 2000) { throw 'The automation tree does not end' }
        $current = $element.Current
        $lines.Add(('  ' * $depth) + ($current.ControlType.ProgrammaticName -replace '^ControlType\.') + ' ' + $current.Name)
        for ($child = $walker.GetFirstChild($element); $child; $child = $walker.GetNextSibling($child)) {
            Visit $child ($depth + 1)
        }
    }
    Visit ([Windows.Automation.AutomationElement]::FromHandle([IntPtr]$handle)) 0
    return $lines
}
if ($InspectWindow) { Read-Tree $InspectWindow; exit 0 }

$Executable = [IO.Path]::GetFullPath($Executable)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
Remove-Item "$OutputDirectory\PASS.txt","$OutputDirectory\FAIL.txt","$OutputDirectory\automation.txt" -ErrorAction SilentlyContinue
$script:tree = @()

function Await([string]$reason, [scriptblock]$check, [int]$timeout = 10) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeout)
    do {
        if ($process.HasExited) { throw "${reason}: the application exited with $($process.ExitCode)" }
        # A screen switch can invalidate elements while they are being read.
        try { $value = & $check } catch [Windows.Automation.ElementNotAvailableException] { $value = $null }
        if ($value) { return $value }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $reason"
}
function Missing([string[]]$lines, [string[]]$names) {
    $present = @($lines | ForEach-Object { $_.Trim() })
    return @($names | Where-Object { $present -cnotcontains $_ })
}
function Expect([string]$reason, [string[]]$names) {
    $null = Await "$reason. Expected: $($names -join ', ')" {
        $script:tree = @(Read-Tree $handle)
        (Missing $script:tree $names).Count -eq 0
    }
}
function Find-Button([string]$name) {
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
    return Await "no button '$name'" {
        [Windows.Automation.AutomationElement]::FromHandle($handle).FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    }
}
function Invoke([string]$name) {
    (Find-Button $name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function EditorNames([int]$returns) {
    # In document order: controls before, inside and after both scroll areas.
    'Text 300 ms', "Text Returned $returns", 'Button Longer', 'Button Replace screen',
        'Text End of editor', 'Button Row 0', 'Text Detail 0', 'Text After the list'
}
function Numbers([string]$pattern) {
    # The numbers of the matching elements, in the order a screen reader meets them.
    return @($script:tree | ForEach-Object { if ($_ -cmatch $pattern) { [int]$Matches[1] } })
}
function RowProblem([int]$expected) {
    $script:tree = @(Read-Tree $handle)
    $rows = @(Numbers '^ *Button Row (\d+)$')
    if ($rows.Count -lt 5) { return "only $($rows.Count) rows" }
    # Item order, without gaps or duplicates: each row directly follows the previous one.
    for ($i = 1; $i -lt $rows.Count; $i++) {
        if ($rows[$i] -ne $rows[$i - 1] + 1) { return "rows out of item order: $($rows -join ',')" }
    }
    $details = @(Numbers '^ *Text Detail (\d+)$')
    if (($rows -join ',') -ne ($details -join ',')) { return "rows $($rows -join ',') but details $($details -join ',')" }
    # Even rows are labelled groups. A container that had a label for another row
    # must not stay behind as a group without a name.
    $unnamed = @($script:tree | Where-Object { $_ -cmatch '^ *Group *$' }).Count
    if ($unnamed) { return "$unnamed unnamed groups around rows $($rows -join ',')" }
    $groups = @(Numbers '^ *Group Group (\d+)$')
    $labelled = @($rows | Where-Object { $_ % 2 -eq 0 })
    if (($groups -join ',') -ne ($labelled -join ',')) { return "groups $($groups -join ',') for rows $($rows -join ',')" }
    if ($rows -notcontains $expected) { return "row $expected is missing from $($rows[0])-$($rows[-1])" }
}

function Focus-Button([string]$name) {
    (Find-Button $name).SetFocus()
    Expect-Focus $name 'it was focused'
}
function Expect-Focus([string]$name, [string]$reason) {
    $null = Await "'$name' has no keyboard focus after $reason" { (Find-Button $name).Current.HasKeyboardFocus }
}

$process = $null
try {
    $process = Start-Process $Executable -WorkingDirectory (Split-Path $Executable) -PassThru `
        -RedirectStandardOutput "$OutputDirectory\application.log" -RedirectStandardError "$OutputDirectory\application.err"
    $null = $process.Handle
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'RootReplacementApp'))
    $window = Await 'no top-level window' {
        [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
    } 60
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    Expect 'initial editor' (EditorNames 0)
    for ($round = 1; $round -le $Rounds; $round++) {
        Invoke 'Replace screen'
        Expect "round $round prompt" @('Text Leave the editor?', 'Button Return')
        # The outgoing screen must leave the tree as well.
        if ($script:tree -match '^ *(Text (Returned|Detail)|Button Row) ') { throw "round ${round}: the prompt still exposes the editor" }
        Invoke 'Return'
        Expect "round $round editor" (EditorNames $round)
        if ($script:tree -match 'Leave the editor') { throw "round ${round}: the editor still exposes the prompt" }
    }
    $fresh = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -InspectWindow ([long]$handle))
    if ($LASTEXITCODE -ne 0) { throw 'The second automation client failed' }
    $absent = Missing $fresh (EditorNames $Rounds)
    if ($absent.Count) { $script:tree = $fresh; throw "A new automation client misses: $($absent -join ', ')" }

    # Two keyed buttons change places and keep their controls. The focused one
    # must keep the keyboard, in both directions.
    foreach ($order in 'Neighbor,Swap', 'Swap,Neighbor') {
        Focus-Button 'Swap'
        Invoke 'Swap'
        $null = Await "the buttons are not in the order $order" {
            $script:tree = @(Read-Tree $handle)
            (@($script:tree | ForEach-Object { if ($_ -cmatch '^ *Button (Swap|Neighbor)$') { $Matches[1] } }) -join ',') -eq $order
        }
        Expect-Focus 'Swap' "the order became $order"
    }

    # The list is the only scroll area whose first row is a button named Row.
    $areas = [Windows.Automation.AutomationElement]::FromHandle($handle).FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true))
    $list = $areas | Where-Object {
        $_.FindFirst([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Row 0'))
    } | Select-Object -First 1
    if (-not $list) { throw 'The virtual list has no scroll pattern' }
    $scroll = $list.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    # 1000 rows of 52 points in a 260 point viewport. Down, then back up, so rows
    # leave the list, wait in the renderer and return with another row's content.
    function Scroll-Rows([double]$percent) {
        $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll, $percent)
        $expected = [Math]::Min(999, [int][Math]::Floor($percent / 100 * (1000 * 52 - 260) / 52) + 2)
        $script:problem = 'not read'
        try { $null = Await "rows at $percent%" { $script:problem = RowProblem $expected; -not $script:problem } }
        catch { throw "$_ ($script:problem)" }
    }
    foreach ($percent in 0.5, 1, 2, 5, 50, 100, 50, 5, 2, 1, 0) { Scroll-Rows $percent }
    # Rows that return above a focused row must not take the keyboard from it.
    # Use the wheel: WinUI moves the focus itself on SetScrollPercent.
    # A percentage set right after another one can stop short, so repeat it until
    # rows have left at the top.
    $null = Await 'the list did not scroll away from its first row' {
        $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll, 1)
        Start-Sleep -Milliseconds 300
        $script:problem = RowProblem 12
        -not $script:problem -and (Numbers '^ *Button Row (\d+)$')[0] -gt 0
    }
    Focus-Button 'Row 12'
    $script:tree = @(Read-Tree $handle)
    $first = (Numbers '^ *Button Row (\d+)$')[0]
    if ($first -eq 0) { throw 'Focusing row 12 scrolled the list to its first row' }
    $bounds = $list.Current.BoundingRectangle
    $null = [Wheel]::SetCursorPos([int]($bounds.X + $bounds.Width / 2), [int]($bounds.Y + $bounds.Height / 2))
    $null = Await 'no row returned above the focused row' {
        [Wheel]::mouse_event(0x0800, 0, 0, 120, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 300
        $script:problem = RowProblem 12
        -not $script:problem -and (Numbers '^ *Button Row (\d+)$')[0] -lt $first
    }
    Expect-Focus 'Row 12' 'rows returned above it'
    if ((Missing $script:tree @('Text After the list')).Count) { throw 'Scrolling hid the text after the list' }

    $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    if (-not $process.WaitForExit(15000)) { throw 'The application did not exit after its window closed' }
    if ($process.ExitCode -ne 0) { throw "Exit code $($process.ExitCode) after closing the window" }
    $summary = "PASS WinUI automation tree after $Rounds root replacements, from a new client, in item order while scrolling recycled rows, with keyboard focus kept"
    $summary | Set-Content "$OutputDirectory\PASS.txt"
    Write-Output $summary
}
catch {
    $script:tree | Set-Content "$OutputDirectory\automation.txt"
    $log = Get-Content "$OutputDirectory\application.log","$OutputDirectory\application.err" -Raw -ErrorAction SilentlyContinue
    "$_`n`n$log" | Set-Content "$OutputDirectory\FAIL.txt"
    Write-Error "$_`n$log" -ErrorAction Continue
    exit 1
}
finally {
    if ($process -and -not $process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
}
