import json, os, re, sys, urllib.request, urllib.error

BASE = os.environ.get("LAUNCHER_BASE", "http://127.0.0.1:16662")
DATA = os.environ.get("LAUNCHER_DATA", "/tmp/ml-publish/data")
fails = []
def check(name, cond, extra=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  {extra}" if extra and not cond else ""))
    if not cond: fails.append(name)

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k): return None
opener = urllib.request.build_opener(NoRedirect)

def req(method, path, headers=None, data=None):
    r = urllib.request.Request(BASE + path, method=method, data=data,
        headers={"User-Agent": "Mozilla/5.0 Chrome/126", **(headers or {})})
    try:
        resp = opener.open(r, timeout=15)
        return resp.status, dict(resp.headers), resp.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), e.read().decode("utf-8", "replace")

# 鉴权：未登录拦截 -> 首次设置 -> 带会话 Cookie 继续
s, h, b = req("GET", "/api/accounts")
check("unauth api 401", s == 401, str(s))
s, h, b = req("GET", "/", {"Accept": "text/html"})
check("unauth home redirects login", s in (301, 302) and "/login" in h.get("Location", ""), f"{s} {h.get('Location')}")
s, h, b = req("POST", "/api/auth/login", {"Content-Type": "application/json"},
              json.dumps({"username": "admin", "password": "admin123"}).encode())
check("auth default login ok", s == 200, f"{s} {b[:100]}")
AUTH_COOKIE = h.get("Set-Cookie", "").split(";")[0]
check("auth cookie issued", AUTH_COOKIE.startswith("muse_launcher_auth="), AUTH_COOKIE[:40])
_orig_req = req
def req(method, path, headers=None, data=None):
    return _orig_req(method, path, {"Cookie": AUTH_COOKIE, **(headers or {})}, data)
s, h, b = req("POST", "/api/auth/login", {"Content-Type": "application/json"},
              json.dumps({"username": "admin", "password": "wrong-password"}).encode())
check("auth wrong password 401", s == 401, str(s))
s, h, b = req("POST", "/api/auth/change-credentials", {"Content-Type": "application/json"},
              json.dumps({"currentPassword": "admin123", "newUsername": "admin",
                          "newPassword": "test-password-123"}).encode())
check("auth change credentials ok", s == 200, f"{s} {b[:100]}")
AUTH_COOKIE = h.get("Set-Cookie", AUTH_COOKIE).split(";")[0]

# 建账号
s, h, b = req("POST", "/api/accounts")
acct = json.loads(b); aid = acct["id"]
print("account", aid)
P = f"/muse/{aid}"

# 1. 未登录首页：桥注入 + base
s, h, b = req("GET", P + "/", {"Sec-Fetch-Mode": "navigate", "Sec-Fetch-Dest": "iframe"})
check("home 200", s == 200, str(s))
check("bridge injected", "data-muse-web-bridge" in b)
check("base prefix", f'<base href="{P}/">' in b)
check("route fix injected", "data-muse-route-fix" in b)
check("no zstd slice bug", "slice(16)" not in b)

# 2. 跨域到 auth（模拟桥改写后的地址）：Cookie 进服务端容器，XFO 被剥
s, h, b = req("GET", P + "/@/auth.muse.ai/login", {"Referer": BASE + P + "/"})
check("auth login 200", s == 200, f"{s} {b[:100]}")
check("auth base prefix", f'<base href="{P}/@/auth.muse.ai/">' in b)
check("x-frame-options stripped", "X-Frame-Options" not in h)
check("set-cookie not leaked to browser", "auth_sess" not in h.get("Set-Cookie", ""))

# 3. auth 表单 POST（相对 action 经 base 解析到 auth 前缀），绝对重定向回主站被改写
s, h, b = req("POST", P + "/@/auth.muse.ai/do-login",
              {"Referer": BASE + P + "/@/auth.muse.ai/login",
               "Content-Type": "application/x-www-form-urlencoded"}, data=b"u=1")
check("auth post 302", s == 302, f"{s} {b[:100]}")
check("absolute redirect rewritten to proxy", h.get("Location") == P + "/callback?code=123", h.get("Location", ""))

# 4. 回调设置 hatch_sess，相对重定向被改写（此前落到启动器根路径）
s, h, b = req("GET", h["Location"])
check("callback 302", s == 302, str(s))
check("relative redirect rewritten", h.get("Location") == P + "/home", h.get("Location", ""))

# 5. 登录后首页可用
s, h, b = req("GET", h["Location"])
check("logged home", s == 200 and "logged-in-home" in b, b[:200])

# 6. API 带登录态；根相对兜底（Referer 归属）
s, h, b = req("GET", P + "/api/me")
check("api/me logged", json.loads(b)["logged"] is True, b)
s, h, b = req("GET", "/api/me", {"Referer": BASE + P + "/home"})
check("root fallback api/me logged", s == 200 and json.loads(b)["logged"] is True, f"{s} {b[:120]}")

# 7. 账号列表登录态（JSON 落盘格式）
s, h, b = req("GET", "/api/accounts")
check("accounts logged=true", json.loads(b)["accounts"][0]["logged"] is True, b)
s, h, b = req("GET", f"/api/auth/{aid}")
check("auth endpoint logged", json.loads(b)["logged"] is True, b)

# 8. Facebook 链：跨域重定向 + fb cookie
s, h, b = req("GET", P + "/@/www.facebook.com/login")
check("fb redirect rewritten to auth proxy", h.get("Location") == P + "/@/auth.muse.ai/fb-callback", h.get("Location", ""))

# 9. 落盘包含三域 cookie
cookies = open(f"{DATA}/profiles/acct_{aid}/cookies.txt").read()
for name in ["hatch_sess", "auth_sess", "fb_sess"]:
    check(f"persisted {name}", name in cookies)

# 10. 白名单外域名拒绝（防开放代理）
s, h, b = req("GET", P + "/@/evil.example.com/")
check("non-allowlist host 404", s == 404, str(s))

# 11. Accept-Encoding zstd 不转发
s, h, b = req("GET", P + "/encoding", {"Accept-Encoding": "gzip, deflate, br, zstd"})
check("zstd not forwarded, page readable", "encoding-ok" in b or "encoding-plain" in b, b[:80])

# 12. POST echo：Origin/Referer 还原为上游源
s, h, b = req("POST", P + "/api/echo",
              {"Referer": BASE + P + "/home", "Origin": BASE, "Content-Type": "application/json"},
              data=b'{"x":1}')
echo = json.loads(b)
check("echo body", echo["body"] == '{"x":1}', b)
check("echo origin upstream", echo["origin"] == "http://127.0.0.1:18080", b)
check("echo referer upstream", echo["referer"] == "http://127.0.0.1:18080/home", b)

# 13. SSE 流式透传
s, h, b = req("GET", P + "/api/stream")
check("sse chunks", b.count("data: chunk") == 3, b[:120])

# 14. immutable chunk 缓存（第二次不回源：内容里的计数不变）
s, h, b1 = req("GET", P + "/_next/static/immutable/chunk.js")
s, h, b2 = req("GET", P + "/_next/static/immutable/chunk.js")
check("chunk cache hit", b1 == b2 and "chunk" in b1, f"{b1} vs {b2}")

# 15. 相对重定向端点
s, h, b = req("GET", P + "/rel-redirect")
check("rel-redirect rewritten", h.get("Location") == P + "/home", h.get("Location", ""))

# 16. checkpoint 脱敏诊断上报（第 1 期）：入诊断日志且不带 query/token
s, h, b = req("POST", "/api/diag/checkpoint", {"Content-Type": "application/json"},
              json.dumps({"diag": {"via": "xhr", "status": 403,
                                   "request": "muse.ai/api/auth/check?token=SECRET",
                                   "account": str(aid), "hasUrl": False,
                                   "fields": ["checkpointRequired", "detail"],
                                   "urls": []},
                          "toast": True}).encode())
check("checkpoint diag accepted", s == 200, f"{s} {b[:100]}")
s, h, b = req("GET", "/api/diag/logs")
check("checkpoint diag in logs sanitized", "checkpoint" in b and "via=xhr" in b
      and "checkpointRequired" in b and "SECRET" not in b and "token=" not in b, b[:300])

print("\n" + ("ALL PASS" if not fails else f"FAILURES: {fails}"))
sys.exit(1 if fails else 0)
