import ctypes, ctypes.wintypes as wt, subprocess, time, os, sys

exe = r"C:\Works\GitHubProjects\HundunWorld\Temp\pcverify3\GengDi.exe"
out_login = r"C:\Works\GitHubProjects\HundunWorld\Temp\home_check_login.bmp"
out_home = r"C:\Works\GitHubProjects\HundunWorld\Temp\home_check.bmp"

env = dict(os.environ)
env["LOCALAPPDATA"] = r"C:\Users\33011\AppData\Local"
env["APPDATA"] = r"C:\Users\33011\AppData\Roaming"
env["USERPROFILE"] = r"C:\Users\33011"
env["HOMEDRIVE"] = "C:"
env["HOMEPATH"] = r"\Users\33011"

proc = subprocess.Popen([exe], cwd=os.path.dirname(exe), env=env)
print("pid", proc.pid)

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
try:
    user32.SetProcessDPIAware()
except Exception:
    pass

def find_window():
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
    return found[0] if found else None

def grab(hwnd, left, top, right, bottom, path):
    w, h = right - left, bottom - top
    hdc = user32.GetWindowDC(hwnd)
    memdc = gdi32.CreateCompatibleDC(hdc)
    bmp = gdi32.CreateCompatibleBitmap(hdc, w, h)
    gdi32.SelectObject(memdc, bmp)
    ok = user32.PrintWindow(hwnd, memdc, 2)
    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_ = [("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
                    ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
                    ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
                    ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD)]
    bi = BITMAPINFOHEADER()
    bi.biSize = ctypes.sizeof(BITMAPINFOHEADER); bi.biWidth = w; bi.biHeight = -h
    bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(memdc, bmp, 0, h, buf, ctypes.byref(bi), 0)
    class BITMAPFILEHEADER(ctypes.Structure):
        _pack_ = 1
        _fields_ = [("bfType", wt.WORD), ("bfSize", wt.DWORD), ("bfReserved1", wt.WORD),
                    ("bfReserved2", wt.WORD), ("bfOffBits", wt.DWORD)]
    fh = BITMAPFILEHEADER()
    fh.bfType = 0x4D42; fh.bfOffBits = ctypes.sizeof(BITMAPFILEHEADER) + ctypes.sizeof(BITMAPINFOHEADER)
    fh.bfSize = fh.bfOffBits + w * h * 4
    with open(path, "wb") as f:
        f.write(bytes(fh)); f.write(bytes(bi)); f.write(buf.raw)
    gdi32.DeleteObject(bmp); gdi32.DeleteDC(memdc); user32.ReleaseDC(hwnd, hdc)
    print("grab", path, ok, w, h)

win = None
deadline = time.time() + 30
while time.time() < deadline:
    time.sleep(0.8)
    win = find_window()
    if win:
        break
if not win:
    print("no window"); proc.terminate(); sys.exit(1)

time.sleep(12)
win = find_window() or win
hwnd, left, top, right, bottom = win
try:
    user32.ShowWindow(hwnd, 9)
    user32.SetForegroundWindow(hwnd)
except Exception as e:
    print("focus err", e)
time.sleep(1.5)
grab(hwnd, left, top, right, bottom, out_login)

# press Enter to submit (default login button)
user32.keybd_event(0x0D, 0, 0, 0)
time.sleep(0.08)
user32.keybd_event(0x0D, 0, 2, 0)
time.sleep(15)
win = find_window() or win
hwnd, left, top, right, bottom = win
grab(hwnd, left, top, right, bottom, out_home)

proc.terminate()
