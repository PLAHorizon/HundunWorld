param(
    [string]$Out = "C:\Users\33011\AppData\Local\Temp\hud_screen.png",
    [switch]$FullScreen
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Win32Rect {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@

$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
if (-not $FullScreen) {
    $p = Get-Process -Name FlaxEditor -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($p -and $p.MainWindowHandle -ne 0) {
        $r = New-Object Win32Rect+RECT
        if ([Win32Rect]::GetWindowRect($p.MainWindowHandle, [ref]$r)) {
            $bounds = New-Object System.Drawing.Rectangle($r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
        }
    }
}

$bmp = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
$gfx = [System.Drawing.Graphics]::FromImage($bmp)
$gfx.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$gfx.Dispose()
$bmp.Dispose()

Write-Output ("saved=" + $Out + " size=" + $bounds.Width + "x" + $bounds.Height + " at " + $bounds.Left + "," + $bounds.Top)
