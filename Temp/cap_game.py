import json,time,urllib.request,sys
sys.path.insert(0,'C:/Works/GitHubProjects/HundunWorld/Temp')
from win_cap import find_windows, capture
from PIL import Image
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
        except Exception as e:
            time.sleep(0.8)
    return None
out=sys.argv[1]
t1=float(sys.argv[2]) if len(sys.argv)>2 else 1.8
t2=float(sys.argv[3]) if len(sys.argv)>3 else 0
call("sim_play",{"mode":"game","timeoutMs":6000})
time.sleep(t1)
def shot(path):
    wins=find_windows(pid=13048)
    best=None
    for hwnd,vis,title,cls,rect in wins:
        if title.startswith('Flax Editor'):
            best=hwnd
    if best:
        capture(best, path)
        im=Image.open(path)
        side=420
        im.crop((side,80,im.size[0],im.size[1])).save(path.replace('.png','_game.png'))
        print('captured', path)
if t2<=0:
    shot(out)
else:
    shot(out)
    time.sleep(t2)
    shot(out.replace('.png','_b.png'))
call("sim_stop",{"timeoutMs":10000})
