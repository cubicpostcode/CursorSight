# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.

# Installs the Store package layout, presses its one OK, and checks from outside the package that Ollama landed where every
# program can find it. It really installs Ollama and a model, so it refuses to run anywhere but on a throwaway CI machine.
#   usage: package-check.ps1 -Layout <folder with AppxManifest.xml>
param([Parameter(Mandatory)][string]$Layout)
$ErrorActionPreference = 'Stop'
if ($env:CI -ne 'true') { throw 'Only for throwaway CI machines.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W {
  delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32")] static extern bool EnumWindows(Each e, IntPtr l);
  [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
  public static IntPtr Find(int pid, string title) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); var s = new StringBuilder(200); GetWindowText(h, s, 200);
      if (p == pid && IsWindowVisible(h) && s.ToString() == title) { found = h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
}
'@
$failed = 0
function Check($what, [bool]$ok, $detail = '') { if ($ok) { "ok    $what  $detail" } else { "FAIL  $what  $detail"; $script:failed++ } }
function Until([scriptblock]$test, $seconds) { $end = (Get-Date).AddSeconds($seconds); do { if (& $test) { return $true }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $end); $false }
function Field($root, $name) {
    $AE = [Windows.Automation.AutomationElement]; $PC = [Windows.Automation.PropertyCondition]
    $e = $root.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition((New-Object $PC($AE::NameProperty, $name)), (New-Object $PC($AE::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))))
    if ($e) { $e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
}
function Models { try { @((Invoke-RestMethod http://localhost:11434/api/tags -TimeoutSec 5).models.name) } catch { @() } }

$manifest = Join-Path $Layout 'AppxManifest.xml'
$name = ([xml](Get-Content $manifest -Raw)).Package.Identity.Name
New-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' AllowDevelopmentWithoutDevLicense 1 -Type DWord
Add-AppxPackage -Register $manifest
$package = Get-AppxPackage -Name $name
$private = "$env:LOCALAPPDATA\Packages\$($package.PackageFamilyName)\LocalCache"
$settings = "$private\Local\CursorSight\settings.json"
$program = "$env:LOCALAPPDATA\Programs\Ollama"
$uninstall = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{44E83376-CE68-45EB-8FC1-393500EB558C}_is1'
"Windows build $([Environment]::OSVersion.Version.Build), package $($package.PackageFullName)"
Check 'Ollama is not here yet' (-not (Test-Path $program))

Start-Process "shell:AppsFolder\$($package.PackageFamilyName)!CursorSight"
$app = $null; $dialog = [IntPtr]::Zero
[void](Until { $script:app = Get-Process CursorSight -ErrorAction SilentlyContinue | Select-Object -First 1; if ($script:app) { $script:dialog = [W]::Find($script:app.Id, 'Set Up Vision AI') }; $script:dialog -ne [IntPtr]::Zero } 60)
Check 'the installed app offers vision AI at its first start' ($dialog -ne [IntPtr]::Zero)
if ($dialog -ne [IntPtr]::Zero) {
    $buttons = [Windows.Automation.AutomationElement]::FromHandle($dialog).FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)))
    $ok = $buttons | Where-Object { $_.Current.Name -eq 'OK, Install' } | Select-Object -First 1
    Check 'it offers to install, not a web page' ($null -ne $ok) (($buttons | ForEach-Object { $_.Current.Name }) -join ' | ')
    if ($ok) {
        $ok.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $main = [Windows.Automation.AutomationElement]::FromHandle([W]::Find($app.Id, 'CursorSight'))
        $clock = [Diagnostics.Stopwatch]::StartNew(); $last = ''
        $done = Until {
            $s = Field $main 'Status'
            if (($s -replace '\d+%', '') -ne $script:last) { Write-Host ("[{0:n0} s] {1}" -f $clock.Elapsed.TotalSeconds, $s); $script:last = $s -replace '\d+%', '' }
            (Test-Path $settings) -and (Get-Content $settings -Raw) -match '"EnableOllama": true'
        } 900
        Check 'one OK sets everything up' $done "$([int]$clock.Elapsed.TotalSeconds) s; $(Field $main 'Under pointer')"
    }
}
# This script runs outside the package, so it sees what every other program sees.
Check 'the program is in its usual folder' (Test-Path "$program\ollama.exe")
Check 'Windows lists it for uninstalling' (Test-Path $uninstall)
Check 'it is on the user path' ([Environment]::GetEnvironmentVariable('Path', 'User') -like '*Ollama*')
Check 'it is in the Start menu' ([bool](Get-ChildItem "$env:APPDATA\Microsoft\Windows\Start Menu\Programs" -Recurse -Filter 'Ollama*.lnk'))
Check 'no part of it is in the private folder' (-not (Get-ChildItem $private -Recurse -Force -ErrorAction SilentlyContinue | Where-Object FullName -match 'ollama')) `
    ((Get-ChildItem $private -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName.Substring($private.Length) } | Select-Object -First 15) -join ' ')
Check 'CursorSight keeps its own settings in the private folder' ((Test-Path $settings) -and -not (Test-Path "$env:LOCALAPPDATA\CursorSight\settings.json"))
Check 'the model is there' ((Models) -match 'qwen3-vl') ((Models) -join ', ')

if ($app -and -not $app.HasExited) { [void]$app.CloseMainWindow(); [void]$app.WaitForExit(15000) }
Remove-AppxPackage $package.PackageFullName
Check 'uninstalling CursorSight keeps Ollama' (Test-Path "$program\ollama.exe")
Get-Process 'ollama*' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process "$program\ollama.exe" serve -WindowStyle Hidden
Check 'and Ollama still starts, with its model' (Until { [bool]((Models) -match 'qwen3-vl') } 40)
if ($failed) { "$failed failed"; exit 1 }
'Package check passed'
