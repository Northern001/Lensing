"""Minimal plain-HTTP forwarding proxy for the TurboGet test suite.

Only what the tests need: accepts absolute-URI requests ("GET http://host/path
HTTP/1.1"), forwards them to the origin with the origin-form target, and relays
the response bytes back. One request per client connection (the range server
closes connections after every response, so keep-alive is not required).
HTTPS/CONNECT is intentionally not implemented.
"""
import socket
import threading
from urllib.parse import urlsplit


class ProxyServer:
    def __init__(self, upstream=None):
        # upstream: optional (host, port) override. When set, every request is
        # forwarded there regardless of the URL's host, which lets a test use
        # a fake host name to prove the client really went through the proxy
        # (WinHTTP bypasses proxies for loopback addresses on its own).
        self.upstream = upstream
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.listen(32)
        self.port = self.sock.getsockname()[1]
        self.hits = 0
        self.rejected = 0
        self.running = True
        self.thread = threading.Thread(target=self._accept, daemon=True)
        self.thread.start()

    def close(self):
        self.running = False
        try:
            self.sock.close()
        except OSError:
            pass

    def _accept(self):
        while self.running:
            try:
                client, _ = self.sock.accept()
            except OSError:
                return
            self.hits += 1
            threading.Thread(target=self._handle, args=(client,), daemon=True).start()

    def _handle(self, client):
        upstream = None
        try:
            data = b""
            while b"\r\n\r\n" not in data:
                block = client.recv(65536)
                if not block:
                    return
                data += block
                if len(data) > 256 * 1024:
                    return
            head, _, rest = data.partition(b"\r\n\r\n")
            lines = head.split(b"\r\n")
            method, target, version = lines[0].split(b" ", 2)
            if not target.lower().startswith(b"http://"):
                self.rejected += 1
                client.sendall(b"HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n")
                return
            parts = urlsplit(target.decode("latin-1"))
            if self.upstream:
                host, port = self.upstream
            else:
                host = parts.hostname or ""
                port = parts.port or 80
            path = parts.path or "/"
            if parts.query:
                path += "?" + parts.query
            forwarded = [b"%s %s %s" % (method, path.encode("latin-1"), version)]
            for line in lines[1:]:
                low = line.lower()
                if low.startswith(b"proxy-connection:"):
                    continue
                forwarded.append(line)
            request = b"\r\n".join(forwarded) + b"\r\n\r\n" + rest

            upstream = socket.create_connection((host, port), timeout=30)
            upstream.sendall(request)
            while True:
                block = upstream.recv(65536)
                if not block:
                    break
                client.sendall(block)
        except Exception:
            pass
        finally:
            for s in (upstream, client):
                try:
                    if s is not None:
                        s.close()
                except OSError:
                    pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()
        return False
