#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""混沌世界·纪元 网页文档库（零依赖本地服务器）

用法：
    cd docs/worldsetting/web
    python serve.py            # 默认 8848 端口
    python serve.py 9000       # 指定端口

打开：http://localhost:8848/

说明：
- 静态页面来自本目录（web/）。
- Markdown 源文件来自上一级目录（docs/worldsetting/*.md）。
- 编辑保存会写回对应的 .md，并在 web/_bak/ 下保留时间戳备份。
"""
import json
import os
import re
import sys
import time
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote, urlparse

WEB_DIR = os.path.dirname(os.path.abspath(__file__))
DOC_DIR = os.path.dirname(WEB_DIR)
BAK_DIR = os.path.join(WEB_DIR, "_bak")


def safe_md_name(name):
    """只允许 docs 目录下的普通 .md 文件名，拒绝目录穿越。"""
    if not name or not name.endswith(".md"):
        return None
    if os.path.basename(name) != name:
        return None
    if "/" in name or "\\" in name or ".." in name:
        return None
    return name


class Handler(SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=WEB_DIR, **kwargs)

    def log_message(self, fmt, *args):  # 保持终端干净
        pass

    def end_headers(self):
        self.send_header("Cache-Control", "no-store")
        super().end_headers()

    def _json(self, obj, code=200):
        data = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        path = unquote(urlparse(self.path).path)
        if path == "/api/docs":
            docs = []
            for f in sorted(os.listdir(DOC_DIR)):
                fp = os.path.join(DOC_DIR, f)
                if f.endswith(".md") and os.path.isfile(fp):
                    with open(fp, encoding="utf-8") as fh:
                        docs.append({"name": f, "content": fh.read()})
            return self._json({"docs": docs})

        if path.startswith("/api/doc/"):
            name = safe_md_name(unquote(path[len("/api/doc/"):]))
            if not name:
                return self._json({"error": "bad name"}, 400)
            fp = os.path.join(DOC_DIR, name)
            if not os.path.isfile(fp):
                return self._json({"error": "not found"}, 404)
            with open(fp, encoding="utf-8") as fh:
                return self._json({"name": name, "content": fh.read()})

        return super().do_GET()

    def do_POST(self):
        path = unquote(urlparse(self.path).path)
        try:
            ln = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            ln = 0
        raw = self.rfile.read(ln) if ln else b"{}"
        try:
            body = json.loads(raw.decode("utf-8"))
        except Exception:
            return self._json({"error": "bad json"}, 400)

        content = body.get("content", "")
        if path.startswith("/api/doc/"):
            name = safe_md_name(unquote(path[len("/api/doc/"):]))
            if not name:
                return self._json({"error": "bad name"}, 400)
            return self._save(name, content, require_exist=True)

        if path == "/api/docs":
            name = safe_md_name(body.get("name", ""))
            if not name:
                return self._json({"error": "bad name"}, 400)
            return self._save(name, content, require_exist=False)

        return self._json({"error": "not found"}, 404)

    def _save(self, name, content, require_exist):
        fp = os.path.join(DOC_DIR, name)
        if require_exist and not os.path.isfile(fp):
            return self._json({"error": "not found"}, 404)
        if not require_exist and os.path.exists(fp):
            return self._json({"error": "exists"}, 409)

        os.makedirs(BAK_DIR, exist_ok=True)
        if os.path.isfile(fp):
            ts = time.strftime("%Y%m%d-%H%M%S")
            with open(fp, encoding="utf-8") as fh:
                old = fh.read()
            with open(os.path.join(BAK_DIR, f"{name}.{ts}.md"), "w", encoding="utf-8") as fh:
                fh.write(old)

        with open(fp, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(content)
        return self._json({"ok": True, "name": name, "size": len(content)})


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8848
    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    print(f"混沌世界·纪元 文档库 -> http://localhost:{port}/")
    print(f"文档目录: {DOC_DIR}")
    print("Ctrl+C 停止")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n已停止")


if __name__ == "__main__":
    main()