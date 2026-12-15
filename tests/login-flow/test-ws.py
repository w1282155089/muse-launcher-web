import base64, json, os, socket, sys, time, urllib.request
time.sleep(2)
# 先登录启动器拿会话 Cookie（鉴权后 WS 代理同样需要）
_req = urllib.request.Request("http://127.0.0.1:16662/api/auth/login",
    data=json.dumps({"username": "admin", "password": "test-password-123"}).encode(),
    headers={"Content-Type": "application/json"}, method="POST")
AUTH_COOKIE = urllib.request.urlopen(_req, timeout=10).headers.get("Set-Cookie", "").split(";")[0]
s = socket.create_connection(("127.0.0.1", 16662), timeout=10)
key = base64.b64encode(os.urandom(16)).decode()
s.sendall((f"GET /muse/1/@/ws.muse.ai/echo HTTP/1.1\r\nHost: 127.0.0.1:16662\r\n"
           f"Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: {key}\r\n"
           f"Sec-WebSocket-Version: 13\r\nOrigin: http://127.0.0.1:16662\r\n"
           f"Referer: http://127.0.0.1:16662/muse/1/home\r\nCookie: {AUTH_COOKIE}\r\n\r\n").encode())
resp = b""
while b"\r\n\r\n" not in resp:
    chunk = s.recv(4096)
    if not chunk: break
    resp += chunk
print(resp.decode("latin1").split("\r\n")[0])
assert b"101" in resp.split(b"\r\n")[0], resp[:200]
msg = b"hello-ws"
mask = os.urandom(4)
masked = bytes(b ^ mask[i % 4] for i, b in enumerate(msg))
s.sendall(bytes([0x81, 0x80 | len(msg)]) + mask + masked)
hdr = b""
while len(hdr) < 2:
    chunk = s.recv(2 - len(hdr))
    if not chunk: break
    hdr += chunk
length = hdr[1] & 0x7F
if length == 126:
    ext = b""
    while len(ext) < 2: ext += s.recv(2 - len(ext))
    length = int.from_bytes(ext, "big")
payload = b""
while len(payload) < length:
    payload += s.recv(length - len(payload))
text = payload.decode()
print(text)
ok = "echo:hello-ws" in text and "hatch_sess=abc123" in text
print("PASS ws proxy with login cookie" if ok else "FAIL ws proxy")
sys.exit(0 if ok else 1)
