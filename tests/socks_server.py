"""Minimal SOCKS5 server for tests (CONNECT only, optional user/pass auth).

Records every request so tests can assert that traffic really went through
the proxy. Not a general-purpose server.
"""
import socket
import struct
import threading


class SocksServer:
    def __init__(self, require_auth=False, user="user", password="pass"):
        self.require_auth = require_auth
        self.user = user
        self.password = password
        self.sessions = []  # (host, port, username)
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.listen(16)
        self.port = self.sock.getsockname()[1]
        self.thread = threading.Thread(target=self._serve, daemon=True)
        self.thread.start()

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass

    def _serve(self):
        while True:
            try:
                conn, _ = self.sock.accept()
            except OSError:
                return
            threading.Thread(target=self._client, args=(conn,), daemon=True).start()

    def _recv_exact(self, conn, n):
        buf = b""
        while len(buf) < n:
            block = conn.recv(n - len(buf))
            if not block:
                return None
            buf += block
        return buf

    def _client(self, conn):
        try:
            head = self._recv_exact(conn, 2)
            if not head or head[0] != 5:
                return
            methods = self._recv_exact(conn, head[1])
            if methods is None:
                return
            use_auth = self.require_auth and 2 in methods
            if not use_auth and 0 not in methods:
                conn.sendall(b"\x05\xff")
                return
            conn.sendall(b"\x05" + (b"\x02" if use_auth else b"\x00"))
            username = ""
            if use_auth:
                ver = self._recv_exact(conn, 2)
                if not ver or ver[0] != 1:
                    return
                username = (self._recv_exact(conn, ver[1]) or b"").decode("utf-8", "replace")
                plen = self._recv_exact(conn, 1)
                if not plen:
                    return
                password = (self._recv_exact(conn, plen[0]) or b"").decode("utf-8", "replace")
                if username != self.user or password != self.password:
                    conn.sendall(b"\x01\x01")
                    return
                conn.sendall(b"\x01\x00")

            req = self._recv_exact(conn, 4)
            if not req or req[0] != 5 or req[1] != 1:
                return
            atyp = req[3]
            if atyp == 1:
                host = socket.inet_ntoa(self._recv_exact(conn, 4))
            elif atyp == 4:
                host = socket.inet_ntop(socket.AF_INET6, self._recv_exact(conn, 16))
            elif atyp == 3:
                ln = self._recv_exact(conn, 1)[0]
                host = (self._recv_exact(conn, ln) or b"").decode("utf-8", "replace")
            else:
                return
            port = struct.unpack("!H", self._recv_exact(conn, 2))[0]
            self.sessions.append((host, port, username))

            try:
                upstream = socket.create_connection((host, port), timeout=10)
            except OSError:
                conn.sendall(b"\x05\x05\x00\x01\x00\x00\x00\x00\x00\x00")
                return
            conn.sendall(b"\x05\x00\x00\x01\x00\x00\x00\x00\x00\x00")
            conn.settimeout(None)
            upstream.settimeout(None)

            def pump(a, b):
                try:
                    while True:
                        data = a.recv(16384)
                        if not data:
                            break
                        b.sendall(data)
                except OSError:
                    pass
                finally:
                    try:
                        b.shutdown(socket.SHUT_WR)
                    except OSError:
                        pass

            t = threading.Thread(target=pump, args=(conn, upstream), daemon=True)
            t.start()
            pump(upstream, conn)
            t.join(timeout=5)
            upstream.close()
        except OSError:
            pass
        finally:
            try:
                conn.close()
            except OSError:
                pass
