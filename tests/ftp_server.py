"""Minimal read-only FTP server for tests (PASV, SIZE, REST, RETR).

Not a general server: one control connection at a time, no TLS, no writes.
"""
import os
import socket
import threading
import time


class FtpServer:
    def __init__(self, root, port=0, throttle=0):
        self.root = root
        self.throttle = throttle  # bytes/second for RETR, 0 = unlimited
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("127.0.0.1", port))
        self.sock.listen(5)
        self.port = self.sock.getsockname()[1]
        self.thread = threading.Thread(target=self._serve, daemon=True)
        self.thread.start()
        self.requests = []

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

    def _client(self, conn):
        conn.sendall(b"220 TurboGet test FTP\r\n")
        f = conn.makefile("rb")
        rest = 0
        data_listener = None
        cwd = ""
        try:
            while True:
                line = f.readline()
                if not line:
                    return
                text = line.decode("utf-8", "replace").strip()
                if not text:
                    continue
                cmd, _, arg = text.partition(" ")
                cmd = cmd.upper()
                self.requests.append(text)
                if cmd == "USER":
                    conn.sendall(b"331 password required\r\n")
                elif cmd == "PASS":
                    conn.sendall(b"230 logged in\r\n")
                elif cmd == "TYPE":
                    conn.sendall(b"200 type set\r\n")
                elif cmd in ("PASV", "EPSV"):
                    if data_listener:
                        data_listener.close()
                    data_listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
                    data_listener.bind(("127.0.0.1", 0))
                    data_listener.listen(1)
                    p = data_listener.getsockname()[1]
                    if cmd == "EPSV":
                        conn.sendall(("229 Entering Extended Passive Mode (|||%d|)\r\n" % p).encode())
                    else:
                        conn.sendall(("227 Entering Passive Mode (127,0,0,1,%d,%d)\r\n"
                                      % (p >> 8, p & 0xFF)).encode())
                elif cmd == "SIZE":
                    path = os.path.join(self.root, arg.lstrip("/"))
                    if os.path.isfile(path):
                        conn.sendall(("213 %d\r\n" % os.path.getsize(path)).encode())
                    else:
                        conn.sendall(b"550 no such file\r\n")
                elif cmd == "REST":
                    rest = int(arg or "0")
                    conn.sendall(b"350 restarting\r\n")
                elif cmd == "RETR":
                    path = os.path.join(self.root, arg.lstrip("/"))
                    if not os.path.isfile(path):
                        conn.sendall(b"550 no such file\r\n")
                        continue
                    if not data_listener:
                        conn.sendall(b"425 use PASV first\r\n")
                        continue
                    conn.sendall(b"150 opening data connection\r\n")
                    try:
                        data, _ = data_listener.accept()
                        with open(path, "rb") as fh:
                            fh.seek(rest)
                            while True:
                                block = fh.read(32768)
                                if not block:
                                    break
                                data.sendall(block)
                                if self.throttle:
                                    time.sleep(len(block) / float(self.throttle))
                        data.close()
                        conn.sendall(b"226 transfer complete\r\n")
                    except OSError:
                        try:
                            conn.sendall(b"426 transfer aborted\r\n")
                        except OSError:
                            pass
                    finally:
                        rest = 0
                        data_listener.close()
                        data_listener = None
                elif cmd == "CWD":
                    cwd = arg
                    conn.sendall(b"250 ok\r\n")
                elif cmd == "PWD":
                    conn.sendall(b'257 "/" is current directory\r\n')
                elif cmd == "FEAT":
                    conn.sendall(b"211-Features:\r\n REST STREAM\r\n SIZE\r\n211 End\r\n")
                elif cmd == "QUIT":
                    conn.sendall(b"221 bye\r\n")
                    return
                else:
                    conn.sendall(b"502 not implemented\r\n")
        except OSError:
            pass  # client killed mid-transfer (cancel tests)
        finally:
            if data_listener:
                data_listener.close()
            try:
                conn.close()
            except OSError:
                pass
