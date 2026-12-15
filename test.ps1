# Checks the running button. Mutes your mics for about 2 seconds, then puts them back.
param([string]$Shots)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom("$PSScriptRoot\MicButton.exe")
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class W {
  public struct R { public int L, T, Rt, B; }
  [DllImport("user32", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32")] static extern IntPtr WindowFromPoint(long p);
  [DllImport("user32")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32")] public static extern bool SetProcessDPIAware();
  [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32")] public static extern void mouse_event(int f, int x, int y, int d, IntPtr e);
  delegate bool E(IntPtr h, IntPtr l);
  [DllImport("user32")] static extern bool EnumChildWindows(IntPtr p, E e, IntPtr l);
  public static IntPtr At(int x, int y) { return WindowFromPoint(((long)y << 32) | (uint)x); }
  public static string Text(IntPtr h) { var s = new System.Text.StringBuilder(200); GetWindowText(h, s, 200); return s.ToString(); }
  public static IntPtr Button(uint pid) {
    IntPtr f = IntPtr.Zero;
    EnumChildWindows(FindWindow("Shell_TrayWnd", null), (h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid) f = h; return true; }, IntPtr.Zero);
    return f;
  }
}
'@
[void][W]::SetProcessDPIAware()
function Check($name, $ok) { if (-not $ok) { throw "FAIL $name" }; "ok   $name" }
function Click { [void][W]::PostMessage($h, 0x201, 1, 0); [void][W]::PostMessage($h, 0x202, 0, 0); Start-Sleep -Milliseconds 900 }
function Shot($name) {
  if (-not $Shots) { return }
  $b = New-Object Drawing.Bitmap 480, ($r.B - $r.T + 8); $g = [Drawing.Graphics]::FromImage($b)
  $g.CopyFromScreen(0, $r.T - 4, 0, 0, $b.Size); $b.Save("$Shots\$name.png")
}

$app = Get-Process MicButton
$h = [W]::Button($app.Id)
Check 'button is attached to the taskbar' ($h -ne 0)
$r = New-Object W+R; [void][W]::GetWindowRect($h, [ref]$r)
Check "mouse at the button's centre hits the button" ([W]::At(($r.L + $r.Rt) / 2, ($r.T + $r.B) / 2) -eq $h)

$before = [Mic]::Read()
Check "a microphone exists (state: $before)" ($before -ne 'None')
try {
  Click; $after = [Mic]::Read(); Shot "after-click-$after"
  Check "click changes Windows mic state: $before -> $after" ($after -ne $before -and $after -ne 'None')
  Check "label follows: '$([W]::Text($h))'" ([W]::Text($h) -like $(if ($after -eq 'Muted') { '*muted*' } else { '*on*' }))
  [Mic]::Toggle(); Start-Sleep -Milliseconds 900
  Check "change made outside the button is noticed: '$([W]::Text($h))'" ([W]::Text($h) -like $(if ($before -eq 'Muted') { '*muted*' } else { '*on*' }))
  Click; Click
  Check 'two clicks return to the starting state' ([Mic]::Read() -eq $before)
} finally { if ([Mic]::Read() -ne $before) { [Mic]::Toggle() } }

[void][W]::PostMessage($h, 0x10, 0, 0); Start-Sleep -Milliseconds 1800
$again = [W]::Button($app.Id)
Check 'button comes back after being destroyed' ($again -ne 0 -and $again -ne $h)

# Real mouse drag: 300 px right, then back. Borrows your pointer for about a second.
function Left { $q = New-Object W+R; [void][W]::GetWindowRect($again, [ref]$q); $q.L }
function Drag([int]$dx) {
  $y = ($r.T + $r.B) / 2; $x = (Left) + 20
  [void][W]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 80
  [W]::mouse_event(2, 0, 0, 0, 0); Start-Sleep -Milliseconds 80
  try { 1..10 | ForEach-Object { [void][W]::SetCursorPos($x + $dx * $_ / 10, $y); Start-Sleep -Milliseconds 20 } }
  finally { [W]::mouse_event(4, 0, 0, 0, 0) } # never leave the mouse button held
  Start-Sleep -Milliseconds 700
}
Add-Type -AssemblyName System.Windows.Forms
$pointer = [Windows.Forms.Cursor]::Position; $start = Left; $state = [Mic]::Read()
function DragTo($target) { # retries when you move the mouse at the same time
  foreach ($i in 1..8) { if ((Left) -eq $target) { return }; Drag ($target - (Left)) }
}
DragTo 300; Shot 'dragged'
Check "drag moves the button: $start -> $(Left)" ((Left) -eq 300)
Check 'dragging does not toggle the mic' ([Mic]::Read() -eq $state)
DragTo $start
Check 'drag back returns it' ((Left) -eq $start)
[void][W]::SetCursorPos($pointer.X, $pointer.Y)

$cpu = (Get-Process -Id $app.Id).TotalProcessorTime; Start-Sleep 10
$used = ((Get-Process -Id $app.Id).TotalProcessorTime - $cpu).TotalMilliseconds
"info CPU over 10 s: $used ms; mic state now: $([Mic]::Read())"
Shot 'final'
