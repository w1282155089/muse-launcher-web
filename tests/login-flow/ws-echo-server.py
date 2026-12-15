import base64, hashlib, socket, struct, threading

GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"

def handle(conn):
    try:
        data = b""
        while b"\r\n\r\n" not in data:
            chunk = conn.recv(4096)
            if not chunk: return
            data += chunk
        headers = data.decode("latin1")
        key = [l.split(":", 1)[1].strip() for l in headers.split("\r\n") if l.lower().startswith("sec-websocket-key:")][0]
        cookie = next((l.split(":", 1)[1].strip() for l in headers.split("\r\n") if l.lower().startswith("cookie:")), "")
        origin = next((l.split(":", 1)[1].strip() for l in headers.split("\r\n") if l.lower().startswith("origin:")), "")
        accept = base64.b64encode(hashlib.sha1((key + GUID).encode()).digest()).decode()
        conn.sendall((f"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                      f"Sec-WebSocket-Accept: {accept}\r\n\r\n").encode())
        # read one masked text frame
        hdr = conn.recv(2)
        length = hdr[1] & 0x7F
        mask = conn.recv(4)
        payload = b""
        while len(payload) < length:
            payload += conn.recv(length - len(payload))
        msg = bytes(b ^ mask[i % 4] for i, b in enumerate(payload)).decode()
        reply = f"echo:{msg}|cookie:{cookie}|origin:{origin}".encode()
        if len(reply) < 126:
            frame = bytes([0x81, len(reply)])
        else:
            frame = bytes([0x81, 126]) + struct.pack(">H", len(reply))
        conn.sendall(frame + reply)
    except Exception as e:
        print("ws err", e, flush=True)
    finally:
        conn.close()

srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
srv.bind(("127.0.0.1", 18083)); srv.listen(5)
print("ws echo 18083", flush=True)
while True:
    c, _ = srv.accept()
    threading.Thread(target=handle, args=(c,), daemon=True).start()
