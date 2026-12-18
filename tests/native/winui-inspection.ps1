# Run at the repo root against a fresh Counter preview in an interactive
# Windows session. This drives the pointer and keyboard in the preview window.
param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
if (!$env:DOTNATIVE_INSPECT) { throw 'Use the same DOTNATIVE_INSPECT label as the preview.' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,WindowsBase
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class TestInput {
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr extra);
 [DllImport("user32.dll")] public static extern void keybd_event(byte k,byte scan,uint f,UIntPtr extra);
}
'@
[TestInput]::SetProcessDPIAware()|Out-Null
$proc = @(Get-Process dotnative-desktop | Where-Object {
    $_.Path.StartsWith("$PWD\tools\DotNative.DevHost\obj\Previews\Counter\", [StringComparison]::OrdinalIgnoreCase)
})
if ($proc.Count -ne 1) { throw 'Expected one local Counter preview' }
$proc = $proc[0]
if (!$proc -or !$proc.MainWindowHandle) {throw 'Missing preview'}
$hwnd=$proc.MainWindowHandle
[TestInput]::SetForegroundWindow($hwnd)|out-null
Start-Sleep -Milliseconds 400
$window=[Windows.Automation.AutomationElement]::FromHandle($hwnd)
function Named($caption){
 $filter=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$caption)
 $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$filter)
}
function Capture($file){
 AssertPreview
 $box=$window.Current.BoundingRectangle
 $image=[Drawing.Bitmap]::new([int]$box.Width,[int]$box.Height)
 $g=[Drawing.Graphics]::FromImage($image)
 try { $g.CopyFromScreen([int]$box.X,[int]$box.Y,0,0,$image.Size); $image.Save("$OutputDirectory\$file.png",[Drawing.Imaging.ImageFormat]::Png) }finally {$g.Dispose();$image.Dispose()}
}
function AssertPreview {
 if ([TestInput]::GetForegroundWindow() -ne $hwnd) { throw 'Preview lost focus' }
}
function Key($k,$flag){[TestInput]::keybd_event($k,0,$flag,[UIntPtr]::Zero)}
function ClickTarget(){
 AssertPreview
 $btn=Named 'Increment'
 if(!$btn){throw 'Button not found'}
 $box=$btn.Current.BoundingRectangle
 $x=[int]($box.X+$box.Width/2);$y=[int]($box.Y+$box.Height/2)
 if(![TestInput]::SetCursorPos($x,$y)){throw 'Cursor blocked'}
 Start-Sleep -Milliseconds 170
 [TestInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
 Start-Sleep -Milliseconds 90
 [TestInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
}
$server=[Diagnostics.Process]::new()
$server.StartInfo.FileName='dotnet'
$server.StartInfo.Arguments='tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll mcp --project Samples/Counter'
$server.StartInfo.WorkingDirectory=$PWD.Path
$server.StartInfo.UseShellExecute=$false
$server.StartInfo.RedirectStandardInput=$true
$server.StartInfo.RedirectStandardOutput=$true
$server.Start()|Out-Null
function Rpc($method,$params,$seq){
 $m=@{jsonrpc='2.0';method=$method;params=$params}
 if ($seq){$m.id=$seq}
 $server.StandardInput.WriteLine(($m|ConvertTo-Json -Depth 8 -Compress))
 if (!$seq){return}
 do{
 $read=$server.StandardOutput.ReadLineAsync()
 if(!$read.Wait(15000) -or !$read.Result){throw 'No RPC response'}
 $r=$read.Result|ConvertFrom-Json
 }while ($r.id -ne $seq)
 if($r.error -or $r.result.isError){throw $read.Result}
 $r.result
}
function Selection($i){
 $s=(Rpc 'tools/call' @{name='get_selection';arguments=@{}} $i).structuredContent
 $s|ConvertTo-Json -Depth 10|Set-Content "$OutputDirectory\pick-$i.json" -Encoding UTF8
 Write-Host "MCP $i $($s.preview.platform) $($s.node.kind) $($s.node.id) selected $($s.preview.selectedId)"
 return $s
}
try{
 Rpc 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='rc5';version='1'}} 1|out-null
 Rpc 'notifications/initialized' @{} $null
 Capture 'before'
 if(!(Named 'Count: 0')){throw 'Counter must start at 0'}
 $initial=Selection 2
 if($initial.node){throw 'Initial selection not empty'}
 AssertPreview
 try{Key 17 0;Key 16 0;Start-Sleep -Milliseconds 350;ClickTarget}finally{Key 16 2;Key 17 2}
 Start-Sleep -Milliseconds 500
 Capture 'picked'
 $sel=Selection 3
 if($sel.preview.sessionId -ne $initial.preview.sessionId){throw 'Preview restarted'}
 if($sel.node.kind -ne 'Button' -or $sel.node.id -ne $sel.preview.selectedId -or !(Named 'Count: 0')){throw 'Selection or click suppression failed'}
 AssertPreview
 Key 27 0;Key 27 2;Start-Sleep -Milliseconds 400
 Capture 'cleared'
 $cleared=Selection 4
 if($cleared.node -or $cleared.preview.sessionId -ne $initial.preview.sessionId){throw 'Escape did not clear the same session'}
 ClickTarget;Start-Sleep -Milliseconds 600
 Capture 'clicked'
 if(!(Named 'Count: 1')){throw 'Ordinary click failed'}
 Write-Host 'PASS WinUI + MCP'
}finally{$server.StandardInput.Close();if(!$server.WaitForExit(3000)){$server.Kill()}}
