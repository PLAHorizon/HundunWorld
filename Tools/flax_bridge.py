"""Editor agent bridge helper (raw JSON-RPC over HTTP).

Usage:
  python Tools/flax_bridge.py list
  python Tools/flax_bridge.py call <tool> ['{"json":"args"}']
"""
import json
import sys
import urllib.request

URL = "http://localhost:21901/mcp"


def rpc(method, params=None, timeout=180):
    payload = {"jsonrpc": "2.0", "id": 1, "method": method}
    if params is not None:
        payload["params"] = params
    req = urllib.request.Request(
        URL,
        data=json.dumps(payload).encode("utf-8"),
        headers={
            "Content-Type": "application/json",
            "Accept": "application/json, text/event-stream",
        },
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read().decode("utf-8", errors="replace")
    # Streamable HTTP may answer as SSE; take the first data: line that parses.
    if raw.lstrip().startswith("{"):
        return json.loads(raw)
    for line in raw.splitlines():
        if line.startswith("data:"):
            body = line[5:].strip()
            if body:
                try:
                    return json.loads(body)
                except json.JSONDecodeError:
                    continue
    return {"raw": raw}


def call_tool(name, args=None, timeout=180):
    return rpc("tools/call", {"name": name, "arguments": args or {}}, timeout=timeout)


def text_of(result):
    """Flatten an MCP tool result into plain text."""
    if "error" in result:
        return "ERROR: " + json.dumps(result["error"], ensure_ascii=False)
    res = result.get("result", {})
    parts = []
    for item in res.get("content", []):
        if item.get("type") == "text":
            parts.append(item.get("text", ""))
        else:
            parts.append(json.dumps(item, ensure_ascii=False))
    if not parts:
        parts.append(json.dumps(res, ensure_ascii=False))
    return "\n".join(parts)


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    cmd = sys.argv[1]
    if cmd == "list":
        out = rpc("tools/list", {})
        tools = out.get("result", {}).get("tools", [])
        print("tool_count=%d" % len(tools))
        for t in tools:
            props = t.get("inputSchema", {}).get("properties", {})
            req = t.get("inputSchema", {}).get("required", [])
            sig = ",".join(("*" if k in req else "") + k for k in props)
            print("  %s(%s)" % (t["name"], sig))
        return 0
    if cmd == "call":
        if len(sys.argv) < 3:
            print("need tool name")
            return 2
        name = sys.argv[2]
        args = json.loads(sys.argv[3]) if len(sys.argv) > 3 else {}
        timeout = float(sys.argv[4]) if len(sys.argv) > 4 else 180
        print(text_of(call_tool(name, args, timeout=timeout)))
        return 0
    print("unknown cmd: " + cmd)
    return 2


if __name__ == "__main__":
    sys.exit(main())