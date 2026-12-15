import gzip, json, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs

hits = {"chunk": 0}

def make(name):
    class H(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        def log_message(self, fmt, *a): print(name, fmt % a, flush=True)
        def send_body(self, code, body, ct="text/html; charset=utf-8", extra=None):
            if isinstance(body, str): body = body.encode()
            self.send_response(code)
            self.send_header("Content-Type", ct)
            self.send_header("Content-Length", str(len(body)))
            for k, v in (extra or []): self.send_header(k, v)
            self.end_headers()
            if self.command != "HEAD": self.wfile.write(body)
        def redirect(self, loc, extra=None):
            self.send_response(302)
            self.send_header("Location", loc)
            self.send_header("Content-Length", "0")
            for k, v in (extra or []): self.send_header(k, v)
            self.end_headers()
        def do_GET(self): self.handle_req()
        def do_POST(self): self.handle_req()
        def do_HEAD(self): self.handle_req()
        def handle_req(self):
            u = urlparse(self.path); path = u.path
            cookie = self.headers.get("Cookie", "")
            length = int(self.headers.get("Content-Length") or 0)
            body = self.rfile.read(length) if length else b""
            if name == "main":
                if path == "/":
                    if "hatch_sess=" in cookie:
                        return self.send_body(200, "<html><head><title>muse</title></head><body>消息 聊天 logged-in-home</body></html>")
                    return self.send_body(200, """<html><head><title>login</title></head><body>
                        <a href="https://auth.muse.ai/login">Meta 登录</a>
                        <form action="https://auth.muse.ai/do-login" method="post"><button>go</button></form>
                        </body></html>""")
                if path == "/callback":
                    return self.redirect("/home", [("Set-Cookie", "hatch_sess=abc123; Path=/; HttpOnly")])
                if path == "/home":
                    ok = "hatch_sess=" in cookie
                    return self.send_body(200, f"<html><head></head><body>消息 聊天 {'logged-in-home' if ok else 'NOT-LOGGED'}</body></html>")
                if path == "/api/me":
                    return self.send_body(200, json.dumps({"logged": "hatch_sess=" in cookie, "cookie": cookie}), "application/json")
                if path == "/api/echo":
                    return self.send_body(200, json.dumps({"method": self.command, "body": body.decode(), "origin": self.headers.get("Origin"), "referer": self.headers.get("Referer")}), "application/json")
                if path == "/encoding":
                    ae = self.headers.get("Accept-Encoding", "")
                    if "zstd" in ae:
                        return self.send_body(200, b"\x28\xb5\x2f\xfdgarbage", "text/html", [("Content-Encoding", "zstd")])
                    if "gzip" in ae:
                        return self.send_body(200, gzip.compress(b"<html><head></head><body>encoding-ok</body></html>"),
                                              "text/html", [("Content-Encoding", "gzip")])
                    return self.send_body(200, "<html><head></head><body>encoding-plain</body></html>")
                if path == "/api/stream":
                    self.send_response(200)
                    self.send_header("Content-Type", "text/event-stream")
                    self.send_header("Cache-Control", "no-cache")
                    self.send_header("Connection", "close")
                    self.close_connection = True
                    self.end_headers()
                    for i in range(3):
                        self.wfile.write(f"data: chunk{i}\n\n".encode()); self.wfile.flush(); time.sleep(0.05)
                    return
                if path == "/_next/static/immutable/chunk.js":
                    hits["chunk"] += 1
                    return self.send_body(200, f"console.log('chunk{hits['chunk']}')", "text/javascript",
                                          [("Cache-Control", "public, max-age=31536000, immutable")])
                if path == "/rel-redirect":
                    return self.redirect("/home")
            if name == "auth":
                if path == "/login":
                    return self.send_body(200, """<html><head><title>auth</title></head><body>
                        <a href="https://www.facebook.com/login">Facebook</a>
                        <form action="/do-login" method="post"><button>login</button></form>
                        </body></html>""",
                        extra=[("Set-Cookie", "auth_sess=xyz; Path=/; HttpOnly"),
                               ("X-Frame-Options", "DENY")])
                if path == "/do-login":
                    if "auth_sess=" not in cookie:
                        return self.send_body(401, "missing auth cookie: " + cookie)
                    return self.redirect("https://muse.ai/callback?code=123")
                if path == "/fb-callback":
                    return self.redirect("https://muse.ai/callback?code=fb")
                if path == "/api/who":
                    return self.send_body(200, json.dumps({"cookie": cookie}), "application/json")
            if name == "fb":
                if path == "/login":
                    return self.redirect("https://auth.muse.ai/fb-callback",
                        [("Set-Cookie", "fb_sess=fb1; Path=/; HttpOnly")])
            return self.send_body(404, f"mock {name} 404 {path}")
    return H

for name, port in [("main", 18080), ("auth", 18081), ("fb", 18082)]:
    srv = ThreadingHTTPServer(("127.0.0.1", port), make(name))
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    print(name, port, flush=True)
threading.Event().wait()
