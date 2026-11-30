#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""混沌世界·太荒 · HTML 文档库（本地静态服务器）

页面本身是预渲染的纯静态 HTML，可直接双击 index.html 打开；
若需更稳的本地访问（或避免个别浏览器对 file:// 的限制），可用本脚本：

    cd docs/worldsetting/taihuang
    python serve.py            # 默认 8849 端口
    python serve.py 9000       # 指定端口

打开：http://localhost:8849/
"""
import os
import sys
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer


WEB_DIR = os.path.dirname(os.path.abspath(__file__))


class Handler(SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=WEB_DIR, **kwargs)

    def log_message(self, fmt, *args):
        pass

    def end_headers(self):
        self.send_header("Cache-Control", "no-store")
        super().end_headers()


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8849
    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    print(f"混沌世界·太荒 文档库 -> http://localhost:{port}/")
    print(f"目录: {WEB_DIR}")
    print("Ctrl+C 停止")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n已停止")


if __name__ == "__main__":
    main()