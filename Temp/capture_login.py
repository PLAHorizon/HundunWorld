import ctypes, ctypes.wintypes as wt, subprocess, time, os, sys

exe = r"C:\Works\GitHubProjects\HundunWorld\Horizon.Game.GengDi.PC\bin\Debug\net10.0\GengDi.exe"
out = r"C:\Works\GitHubProjects\HundunWorld\Temp\login_check.bmp"

proc = subprocess.Popen([exe], cwd=os.path.dirname(exe))
print("pid", proc.pid)

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
try:
    user32.SetProcessDPIAware()
except Exception:
    pass

# wait for a visible top-level window belonging to the process
hwnd_found = 0
deadline = time.time() + 30
while time.time() < deadline:
    time.sleep(0.7)
    found = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(hwnd, lparam):
        pid = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value == proc.pid and user32.IsWindowVisible(hwnd):
            r = wt.RECT()
            user32.GetWindowRect(hwnd, ctypes.byref(r))
            if (r.right - r.left) > 400 and (r.bottom - r.top) > 300:
                found.append((hwnd, r.left, r.top, r.right, r.bottom))
        return True
    user32.EnumWindows(cb, 0)
    if found:
        hwnd_found = found[0]
        break

if not hwnd_found:
    print("no window found")
    proc.terminate()
    sys.exit(1)

# bring to front
user32.ShowWindow(hwnd_found[0], 9)
try:
    user32.SetForegroundWindow(hwnd_found[0])
except Exception:
    pass
time.sleep(5)

hwnd, left, top, right, bottom = hwnd_found
w, h = right - left, bottom - top
print("window", hwnd, left, top, w, h)

hdc = user32.GetWindowDC(hwnd)
memdc = gdi32.CreateCompatibleDC(hdc)
bmp = gdi32.CreateCompatibleBitmap(hdc, w, h)
gdi32.SelectObject(memdc, bmp)
# PW_RENDERFULLCONTENT = 2 | PW_CLIENTONLY? use 2 (full content) with client area
PrintWindow = user32.PrintWindow
ok = PrintWindow(hwnd, memdc, 2)
print("printwindow", ok)

class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
        ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD),
    ]

bi = BITMAPINFOHEADER()
bi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
bi.biWidth = w
bi.biHeight = -h  # top-down
bi.biPlanes = 1
bi.biBitCount = 32
bi.biCompression = 0

buf = ctypes.create_string_buffer(w * h * 4)
gdi32.GetDIBits(memdc, bmp, 0, h, buf, ctypes.byref(bi), 0)

class BITMAPFILEHEADER(ctypes.Structure):
    _pack_ = 1
    _fields_ = [("bfType", wt.WORD), ("bfSize", wt.DWORD), ("bfReserved1", wt.WORD),
                ("bfReserved2", wt.WORD), ("bfOffBits", wt.DWORD)]

fh = BITMAPFILEHEADER()
fh.bfType = 0x4D42
fh.bfOffBits = ctypes.sizeof(BITMAPFILEHEADER) + ctypes.sizeof(BITMAPINFOHEADER)
fh.bfSize = fh.bfOffBits + w * h * 4
with open(out, "wb") as f:
    f.write(bytes(fh))
    f.write(bytes(bi))
    f.write(buf.raw)
print("saved", out)

gdi32.DeleteObject(bmp)
gdi32.DeleteDC(memdc)
user32.ReleaseDC(hwnd, hdc)
time.sleep(0.5)
proc.terminate()
