# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.

# Opens CursorSight once on the real desktop, checks it through UI Automation as a screen reader would, and closes it.
# It speaks, shows the rulers and moves the pointer briefly. It uses its own settings folder.
#   usage: shell-check.ps1 -App <CursorSight.exe> -Settings <folder> [-Picture <file.png>]
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Settings, [string]$Picture)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class N {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  delegate bool E(IntPtr h, IntPtr l);
  [DllImport("user32")] static extern bool EnumWindows(E e, IntPtr l);
  [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32", EntryPoint="GetWindowLongPtrW")] public static extern IntPtr Style(IntPtr h, int i);
  [DllImport("user32")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
  [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32")] public static extern bool GetCursorPos(out P p);
  [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32")] public static extern void keybd_event(byte k, byte s, uint f, IntPtr e);
  [DllImport("user32")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  public static List<KeyValuePair<IntPtr,string>> Windows(uint pid) {
    var l = new List<KeyValuePair<IntPtr,string>>();
    EnumWindows((h, _) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var s = new StringBuilder(200); GetWindowText(h, s, 200); l.Add(new KeyValuePair<IntPtr,string>(h, s.ToString())); } return true; }, IntPtr.Zero);
    return l; }
}
'@
[void][N]::SetThreadDpiAwarenessContext([IntPtr](-4))
$script:bad = 0
function Check($name, $ok, $detail = '') { if (-not $ok) { $script:bad++ }; "{0}  {1}  {2}" -f $(if ($ok) { 'ok  ' } else { 'FAIL' }), $name, $detail }
function Focused { try { [Windows.Automation.AutomationElement]::FocusedElement.Current.Name } catch { '' } }
function Until([scriptblock]$test, $seconds = 4) { $end = (Get-Date).AddSeconds($seconds); do { if (& $test) { return $true }; Start-Sleep -Milliseconds 150 } while ((Get-Date) -lt $end); $false }
function Press([byte]$key) {
    if ([N]::GetForegroundWindow() -ne $main) { return $false }   # Never type into another app.
    [N]::keybd_event($key, 0, 0, 0); [N]::keybd_event($key, 0, 2, 0); Start-Sleep -Milliseconds 350; $true
}
$hadSettings = Test-Path (Join-Path $Settings 'settings.json')
$was = New-Object N+P; [void][N]::GetCursorPos([ref]$was)
$p = Start-Process $App -ArgumentList '--settings', "`"$Settings`"" -PassThru
try {
    $main = [IntPtr]::Zero
    [void](Until { $w = [N]::Windows($p.Id) | Where-Object Value -eq 'CursorSight' | Select-Object -First 1; if ($w) { $script:main = $w.Key; $true } } 15)
    $main = $script:main
    Check 'window opens' ($main -ne [IntPtr]::Zero)
    Start-Sleep -Milliseconds 1500
    $root = [Windows.Automation.AutomationElement]::FromHandle($main)
    # A new settings folder makes this a first start, which offers vision AI in one question. The answer here is no.
    $setup = [IntPtr]::Zero
    if (Until { $w = [N]::Windows($p.Id) | Where-Object Value -eq 'Set Up Vision AI' | Select-Object -First 1; if ($w) { $script:setup = $w.Key; $true } } 25) {
        $dialog = [Windows.Automation.AutomationElement]::FromHandle($script:setup)
        $names = $dialog.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
        Check 'the first start offers vision AI' ([bool]($names -match '^OK') -and $names -contains 'Cancel') ($names -join ' | ')
        $cancel = $dialog.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Cancel')))
        $cancel.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 800
    } elseif (-not $hadSettings) { Check 'the first start offers vision AI' $false }
    if ($env:CI -and [N]::GetForegroundWindow() -ne $main) {
        # Test machines can have a window of their own in front. Windows allows the switch after a key press.
        [N]::keybd_event(0x12, 0, 0, 0); [void][N]::SetForegroundWindow($main); [N]::keybd_event(0x12, 0, 2, 0); Start-Sleep -Milliseconds 800
        if ((Focused) -ne 'Status') { [N]::keybd_event(0x1B, 0, 0, 0); [N]::keybd_event(0x1B, 0, 2, 0) }
        '      brought to the front by the test'
    }
    $front = [N]::GetForegroundWindow() -eq $main
    if ($front -or -not $env:CI) { Check 'window is in front' $front }
    else { 'SKIP  focus and keyboard: this test machine keeps another window in front' }
    if ($front) { Check 'Status has the focus' (Until { (Focused) -eq 'Status' }) (Focused) }
    # Asked for too early, as on a slow machine, a window has no controls yet and keeps that empty answer. So ask again.
    [void](Until { $script:root = [Windows.Automation.AutomationElement]::FromHandle($main); $null -ne $script:root.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Under pointer'))) } 20)
    $names = $root.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.ControlType.ProgrammaticName.Replace('ControlType.', '') + ':' + $_.Current.Name }
    foreach ($n in 'MenuItem:File', 'MenuItem:Rulers', 'MenuItem:Vision', 'MenuItem:Voice', 'MenuItem:Settings', 'MenuItem:Help', 'Edit:Status', 'Edit:Position', 'Edit:Under pointer') { Check $n ($names -contains $n) }
    function Value($name) {
        $e = $root.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)), (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))))
        $e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    }
    $o = [N]::Windows($p.Id) | Where-Object Value -eq 'CursorSight rulers' | Select-Object -First 1
    Check 'rulers are shown' ($null -ne $o)
    if ($o) {
        $r = New-Object N+R; [void][N]::GetWindowRect($o.Key, [ref]$r); $a = [uint32]0; [void][N]::GetWindowDisplayAffinity($o.Key, [ref]$a)
        Check 'clicks pass through the rulers' (([long][N]::Style($o.Key, -20) -band 0x20) -ne 0)
        Check 'rulers are hidden from capture' ($a -eq 0x11) "affinity $a"
        "      rulers at $($r.L),$($r.T) size $($r.Rt-$r.L)x$($r.B-$r.T)"
    }
    $e = $root.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Rulers')))
    $b = $e.Current.BoundingRectangle
    $x = [int]($b.X + $b.Width / 2); $y = [int]($b.Y + $b.Height / 2)
    $w = New-Object N+R; [void][N]::GetWindowRect($main, [ref]$w); $c = New-Object N+P
    Check 'the menu is inside the window' ($x -gt $w.L -and $x -lt $w.Rt -and $y -gt $w.T -and $y -lt $w.B) "menu at $x,$y; window $($w.L),$($w.T) to $($w.Rt),$($w.B)"
    $script:moved = 0
    [void][N]::SetCursorPos($x, $y)
    $named = Until {
        [void][N]::GetCursorPos([ref]$c)
        if ($c.X -ne $x -or $c.Y -ne $y) { $script:moved++; [void][N]::SetCursorPos($x, $y) }   # Someone is using the mouse.
        (Value 'Under pointer') -match 'Rulers'
    } 6
    Check 'names the control under the pointer' $named "$(Value 'Under pointer') (pointer moved by someone else: $($script:moved) times)"
    Check 'position in percent' ((Value 'Position') -match 'X \d+%, Y \d+%') (Value 'Position')
    [void][N]::SetCursorPos($w.L + 300, $w.B - 40)   # Hovering over an open menu would change its selection.
    if ($front) {
        if (Press 0x79) { Check 'F10 goes to the menu' (Until { (Focused) -eq 'File' }) (Focused) }
        if (Press 0x28) { Check 'Down opens the menu' (Until { (Focused) -eq 'Pause or Resume Tracking' }) (Focused) }
        [void](Press 0x1B); [void](Press 0x1B)
    }
    if ($Picture) {
        $r = New-Object N+R; [void][N]::GetWindowRect($main, [ref]$r)
        $bmp = New-Object Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
        [void][N]::PrintWindow($main, $dc, 2); $g.ReleaseHdc($dc); $bmp.Save($Picture); $g.Dispose(); $bmp.Dispose()
    }
    $root.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    Check 'closes by itself' ($p.WaitForExit(6000)) "exit code $($p.ExitCode)"
}
finally {
    if (-not $p.HasExited) { $p.Kill() }
    [void][N]::SetCursorPos($was.X, $was.Y)
}
$log = Join-Path $Settings 'error.log'
Check 'no errors logged' (-not (Test-Path $log)) $(if (Test-Path $log) { Get-Content $log -Raw })
exit $script:bad
