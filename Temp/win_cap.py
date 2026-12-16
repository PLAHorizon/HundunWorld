import ctypes, ctypes.wintypes as wt, sys
from PIL import Image

user32=ctypes.windll.user32
gdi32=ctypes.windll.gdi32

def find_windows(pid=None, title_sub=None, cls_sub=None):
    res=[]
    EnumProc=ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(hwnd,lparam):
        p=wt.DWORD(); user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        buf=ctypes.create_unicode_buffer(256); user32.GetWindowTextW(hwnd,buf,256)
        cls=ctypes.create_unicode_buffer(256); user32.GetClassNameW(hwnd,cls,256)
        r=wt.RECT(); user32.GetWindowRect(hwnd,ctypes.byref(r))
        vis=user32.IsWindowVisible(hwnd)
        if (pid is None or p.value==pid) and (title_sub is None or title_sub in buf.value) and (cls_sub is None or cls_sub in cls.value):
            res.append((hwnd,vis,buf.value,cls.value,(r.left,r.top,r.right,r.bottom)))
        return True
    user32.EnumWindows(EnumProc(cb),0)
    # children of each window of pid
    if pid is not None:
        tops=[]
        def cb2(hwnd,lparam):
            p=wt.DWORD(); user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
            if p.value==pid: tops.append(hwnd)
            return True
        user32.EnumWindows(EnumProc(cb2),0)
        ChildProc=ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
        for top in tops:
            def ccb(hwnd,lparam):
                buf=ctypes.create_unicode_buffer(256); user32.GetWindowTextW(hwnd,buf,256)
                cls=ctypes.create_unicode_buffer(256); user32.GetClassNameW(hwnd,cls,256)
                r=wt.RECT(); user32.GetWindowRect(hwnd,ctypes.byref(r))
                vis=user32.IsWindowVisible(hwnd)
                if (title_sub is None or title_sub in buf.value) and (cls_sub is None or cls_sub in cls.value):
                    res.append((hwnd,vis,buf.value,cls.value,(r.left,r.top,r.right,r.bottom)))
                return True
            user32.EnumChildWindows(top, ChildProc(ccb),0)
    return res

def capture(hwnd, out):
    r=wt.RECT(); user32.GetWindowRect(hwnd, ctypes.byref(r))
    w=r.right-r.left; h=r.bottom-r.top
    hwndDC=user32.GetWindowDC(hwnd)
    mfcDC=gdi32.CreateCompatibleDC(hwndDC)
    bmp=gdi32.CreateCompatibleBitmap(hwndDC,w,h)
    gdi32.SelectObject(mfcDC,bmp)
    ok=user32.PrintWindow(hwnd, mfcDC, 2)
    if not ok:
        ok=user32.PrintWindow(hwnd, mfcDC, 0)
    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_=[('biSize',wt.DWORD),('biWidth',wt.LONG),('biHeight',wt.LONG),('biPlanes',wt.WORD),('biBitCount',wt.WORD),('biCompression',wt.DWORD),('biSizeImage',wt.DWORD),('biXPelsPerMeter',wt.LONG),('biYPelsPerMeter',wt.LONG),('biClrUsed',wt.DWORD),('biClrImportant',wt.DWORD)]
    bi=BITMAPINFOHEADER(); bi.biSize=ctypes.sizeof(BITMAPINFOHEADER); bi.biWidth=w; bi.biHeight=-h; bi.biPlanes=1; bi.biBitCount=32; bi.biCompression=0
    buf=ctypes.create_string_buffer(w*h*4)
    lines=gdi32.GetDIBits(mfcDC,bmp,0,h,buf,ctypes.byref(bi),0)
    img=Image.frombuffer('RGBA',(w,h),buf,'raw','BGRA',0,1)
    img.convert('RGB').save(out)
    gdi32.DeleteObject(bmp); gdi32.DeleteDC(mfcDC); user32.ReleaseDC(hwnd,hwndDC)
    return ok, (w,h)

if __name__=='__main__':
    pid=int(sys.argv[1]) if len(sys.argv)>1 else None
    if len(sys.argv)>2 and sys.argv[2]=='--list':
        for x in find_windows(pid=pid): print(x)
