"""裸 JSON-RPC 调 HundunAgent 桥（MCP 客户端会话死掉时的旁路）。

用法：python Tools/_mcp_raw.py <tool> ['{"json": "args"}']
桥：http://localhost:21901/mcp（注意必须用 localhost：用 127.0.0.1 会被 HTTP.sys 判 Invalid Hostname）。
"""
import json
import sys
import urllib.request

URL = "http://localhost:21901/mcp"
HEADERS = {"Content-Type": "application/json",
           "Accept": "application/json, text/event-stream",
           "Mcp-Session-Id": "hundun-agent-flax"}


def post(payload):
    req = urllib.request.Request(URL, data=json.dumps(payload).encode(),
                                 headers=HEADERS, method="POST")
    with urllib.request.urlopen(req, timeout=120) as r:
        body = r.read().decode("utf-8", "replace")
    # Streamable HTTP 可能回 SSE（data: {...}）也可能回裸 JSON
    for line in body.splitlines():
        if line.startswith("data: "):
            body = line[6:]
            break
    return json.loads(body)


def main():
    tool = sys.argv[1]
    args = json.loads(sys.argv[2]) if len(sys.argv) > 2 else {}
    out = post({"jsonrpc": "2.0", "id": 2, "method": "tools/call",
                "params": {"name": tool, "arguments": args}})
    res = out.get("result", out)
    # 工具结果统一包成 content[0].text 的 JSON 字符串
    if isinstance(res, dict) and isinstance(res.get("content"), list) and res["content"]:
        text = res["content"][0].get("text", "")
        import os
        cap = int(os.environ.get("MCP_CAP", "4000"))
        print(text[:cap] if cap > 0 else text)
    else:
        print(json.dumps(res, ensure_ascii=False)[:4000])


main()
