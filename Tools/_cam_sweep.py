import json, subprocess, sys, time

RAW = r"C:/Works/GitHubProjects/HundunWorld/Tools/_mcp_raw.py"


def call(tool, args):
    p = subprocess.run([sys.executable, RAW, tool, json.dumps(args)], capture_output=True)
    out = p.stdout.decode("utf-8", "replace")
    try:
        return json.loads(out)
    except Exception:
        return {"raw": out[:200]}


def cam(props):
    r = call("ui_script_set", {"actor": "Camera", "scriptType": "ThirdPersonCamera", "properties": props})
    return r.get("success"), r.get("error", "")


def shot(tag):
    time.sleep(1.2)
    r = call("game_screenshot", {})
    print(tag, (r.get("data") or {}).get("path", r)[:200] if isinstance(r.get("data"), dict) else str(r)[:160])


if __name__ == "__main__":
    mode = sys.argv[1]
    if mode == "sweep":
        pitch = float(sys.argv[2])
        dist = float(sys.argv[3])
        for yaw in (0.0, 90.0, 180.0, 270.0):
            ok, err = cam({"Yaw": yaw, "Pitch": pitch, "Distance": dist})
            shot("p%d_d%d_y%d" % (pitch, dist, yaw))
            print("  set ok=%s %s" % (ok, err[:80]))
    elif mode == "cam":
        print(cam(json.loads(sys.argv[2])))
    elif mode == "shot":
        shot(sys.argv[2])