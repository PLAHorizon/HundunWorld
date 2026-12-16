import json,time,urllib.request,sys
URL="http://localhost:21901/mcp"
def call(name,args=None,timeout=120):
    payload={"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":name,"arguments":args or {}}}
    req=urllib.request.Request(URL,data=json.dumps(payload).encode(),headers={"Content-Type":"application/json","Accept":"application/json, text/event-stream"},method="POST")
    raw=urllib.request.urlopen(req,timeout=timeout).read().decode('utf-8','replace')
    if raw.lstrip().startswith('{'): return json.loads(raw)
    for line in raw.splitlines():
        if line.startswith('data:'): return json.loads(line[5:].strip())
def txt(r):
    try: return r['result']['content'][0]['text']
    except Exception: return json.dumps(r)[:400]
out=sys.argv[1]
delay=float(sys.argv[2]) if len(sys.argv)>2 else 1.9
print(txt(call("sim_play",{"mode":"game","timeoutMs":30000}))[:120])
time.sleep(delay)
print(txt(call("game_screenshot",{"path":out,"includeUI":False}))[:200])
time.sleep(0.05)
print(txt(call("sim_stop",{"timeoutMs":30000}))[:120])
