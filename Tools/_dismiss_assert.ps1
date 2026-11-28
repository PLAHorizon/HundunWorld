Add-Type @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class Win32 {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static List<string> List(uint target) {
    var outp = new List<string>();
    EnumWindows((h, l) => {
      uint pid; GetWindowThreadProcessId(h, out pid);
      if (pid == target && IsWindowVisible(h)) {
        var sb = new StringBuilder(512); GetWindowText(h, sb, 512);
        outp.Add(h.ToInt64() + "|" + sb.ToString());
      }
      return true;
    }, IntPtr.Zero);
    return outp;
  }
}
"@
$proc = Get-Process FlaxEditor -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Output "NO_EDITOR"; exit 0 }
Write-Output ("editor pid=" + $proc.Id)
$wins = [Win32]::List([uint32]$proc.Id)
foreach ($w in $wins) { Write-Output ("win " + $w) }
foreach ($w in $wins) {
  $parts = $w.Split('|')
  $title = $parts[1]
  if ($title -eq 'Error' -or $title -like '*Assertion*') {
    $h = [IntPtr][long]$parts[0]
    [Win32]::SendMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    Write-Output ("closed " + $parts[0])
  }
}