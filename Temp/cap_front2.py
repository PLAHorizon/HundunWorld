import json,time,urllib.request,sys,ctypes
sys.path.insert(0,'C:/Works/GitHubProjects/HundunWorld/Temp')
from win_cap import find_windows
from PIL import ImageGrab, Image
user32=ctypes.windll.user32
URL="http://localhost:21901/mcp"
def call(name,args=None,timeout=180):
    for attempt in range(4):
        try:
            payload={"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":name,"arguments":args or {}}}
            req=urllib.request.Request(URL,data=json.dumps(payload).encode(),headers={"Content-Type":"application/json","Accept":"application/json, text/event-stream"},method="POST")
            raw=urllib.request.urlopen(req,timeout=timeout).read().decode('utf-8','replace')
            if raw.lstrip().startswith('{'): return json.loads(raw)
            for line in raw.splitlines():
                if line.startswith('data:'): return json.loads(line[5:].strip())
        except Exception:
            time.sleep(0.8)
    return None
out=sys.argv[1]
t1=float(sys.argv[2]) if len(sys.argv)>2 else 1.7
t2=float(sys.argv[3]) if len(sys.argv)>3 else 1.0
prev=user32.GetForegroundWindow()
wins=find_windows(pid=13048)
hwnd=None; rect=None
for h,w,title,cls,r in wins:
    if title.startswith('Flax Editor'):
        hwnd=h; rect=r
user32.ShowWindow(hwnd, 9)
user32.SetForegroundWindow(hwnd)
time.sleep(0.3)
call("sim_play",{"mode":"game","timeoutMs":6000})
time.sleep(t1)
user32.SetForegroundWindow(hwnd)
time.sleep(0.15)
def grab(path):
    full=ImageGrab.grab()
    print('full screen', full.size, 'rect', rect)
    # editor window starts near (0,0), size from rect; scale if needed
    w=2063; h=1255
    if full.size[0] < w: w=full.size[0]
    if full.size[1] < h: h=full.size[1]
    im=full.crop((0,0,w,h))
    im.save(path)
    im.resize((int(w*0.55),int(h*0.55))).save(path.replace('.png','_small.png'))
grab(out)
if t2>0:
    time.sleep(t2)
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.1)
    grab(out.replace('.png','_b.png'))
call("sim_stop",{"timeoutMs":10000})
try: user32.SetForegroundWindow(prev)
except Exception: pass
