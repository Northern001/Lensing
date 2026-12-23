"""Local HTTP test server for Lensing.

Features used by the test suite:
  * HTTP Range requests (206 + Content-Range), like a real download host
  * per-connection bandwidth throttling (token-bucket via sleep)
  * one-shot fault injection: a given range start fails its first attempt
    (sends half the bytes, then closes the socket) to exercise client retries
  * ``norange`` mode: a server that ignores Range and always sends the full body
  * ``chunked`` mode: Transfer-Encoding: chunked, no Content-Length

Only used by tests/run_tests.py; not part of the shipped tool.
"""
import base64
import os
from email.utils import formatdate
import re
import socket
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote


class Scenario:
    def __init__(self):
        self.mode = "ranges"        # ranges | norange | chunked
        self.throttle = 0           # bytes/sec per connection, 0 = unlimited
        self.root = "."
        self.fault_ranges = set()   # range starts whose first attempt fails
        self.keepalive = False      # if True, do not close after each response
        self.disposition = ""       # Content-Disposition sent with every file
        self.content_type = ""      # override Content-Type (optional)
        self.etag = ""              # ETag header; enables If-Range semantics
        self.auth = None            # (user, pass) -> Basic auth required
        self.lock = threading.Lock()
        self.attempts = {}          # range start -> request count
        self.served = {}            # file name -> request count
        self.inflight = 0           # requests currently being served
        self.max_inflight = 0       # peak concurrent requests
        self.cut_bytes = 0          # >0: every response body is cut to this many bytes, then closed
        self.send_last_modified = True  # send Last-Modified from the file mtime
        self.bytes_sent = 0         # total body bytes written (for retry-efficiency checks)
        self.range_faults = {}      # range start -> {"status": int, "retry_after": str, "times": int, "stall": sec}
        self.fault_hits = {}        # range start -> how many fault responses were served
        self.saw_auth = False       # any request carried an Authorization header
        self.saw_cookie = False     # any request carried a Cookie header
        self.exact_inflight = False # skip the trailing pace sleep so max_inflight equals real concurrency
        self.routes = {}            # path (no query) -> (bytes, content_type), served without Range semantics
        self.range_status_200 = False  # answer Range requests with 200 + Content-Range + exact partial body (like ModelScope)
        self.max_inflight_reject = 0   # >0: requests beyond this concurrency get 503 (or an abrupt close)
        self.reject_close = False      # with max_inflight_reject: close the connection instead of sending 503
        self.always_503 = False        # non-probe range requests always get 503


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "TGTestServer/1.0"

    def log_message(self, fmt, *args):
        pass

    def setup(self):
        super().setup()
        # Disable Nagle: headers + body are sent as separate small writes and
        # Nagle + delayed ACK would otherwise add ~300 ms to every response.
        try:
            self.connection.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        except OSError:
            pass

    def _begin(self):
        sc = self.server.scenario
        name = unquote(os.path.basename(self.path.split("?", 1)[0]))
        with sc.lock:
            sc.served[name] = sc.served.get(name, 0) + 1
            sc.inflight += 1
            sc.max_inflight = max(sc.max_inflight, sc.inflight)

    def _end(self):
        sc = self.server.scenario
        with sc.lock:
            sc.inflight -= 1

    def do_HEAD(self):
        self._begin()
        try:
            self._serve(head=True)
        finally:
            self._end()

    def do_GET(self):
        self._begin()
        try:
            self._serve(head=False)
        finally:
            self._end()

    # ------------------------------------------------------------------
    def _serve(self, head):
        sc = self.server.scenario
        self.close_connection = not sc.keepalive
        is_probe = (self.headers.get("Range") or "").strip() == "bytes=0-0"
        if (sc.max_inflight_reject and sc.inflight > sc.max_inflight_reject) or (sc.always_503 and not is_probe):
            self.close_connection = True
            if sc.reject_close:
                try:
                    self.connection.close()
                except OSError:
                    pass
                return
            self.send_response(503)
            self.send_header("Content-Length", "0")
            self.send_header("Connection", "close")
            self.end_headers()
            return
        with sc.lock:
            if self.headers.get("Authorization"):
                sc.saw_auth = True
            if self.headers.get("Cookie"):
                sc.saw_cookie = True

        if sc.auth:
            expected = "Basic " + base64.b64encode(
                ("%s:%s" % sc.auth).encode("utf-8")).decode("ascii")
            if self.headers.get("Authorization", "") != expected:
                self.send_response(401)
                self.send_header("WWW-Authenticate", 'Basic realm="tg"')
                self.send_header("Content-Length", "0")
                if not sc.keepalive:
                    self.send_header("Connection", "close")
                self.end_headers()
                return

        raw_path = self.path.split("?", 1)[0]
        name = unquote(os.path.basename(raw_path))
        # Private resources mimic GitHub's settings routes: anonymous requests
        # get a flat 404, only a signed-in cookie reveals the file.
        if name.startswith("private.") and "tg_session=ok" not in (
                self.headers.get("Cookie") or ""):
            self.send_error(404, "Not Found")
            return
        route = sc.routes.get(raw_path)
        if route is not None:
            body, ctype = route
            self.send_response(200)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            if not sc.keepalive:
                self.send_header("Connection", "close")
            self.end_headers()
            if not head:
                try:
                    self.wfile.write(body)
                except OSError:
                    pass
            return
        file_path = os.path.join(sc.root, name)
        if not name or not os.path.isfile(file_path):
            self.send_error(404, "Not Found")
            return
        size = os.path.getsize(file_path)

        start = end = None
        range_header = self.headers.get("Range")
        # If-Range semantics: when the validator does not match, ignore the
        # Range header and send the whole (current) body with a 200. Supports
        # both strong entity-tags and HTTP-date (Last-Modified) validators.
        if range_header and not is_probe and self.headers.get("If-Range"):
            ir = self.headers.get("If-Range").strip()
            match = False
            if ir.startswith('"') or ir.startswith("W/"):
                match = bool(sc.etag) and not ir.startswith("W/") and ir == sc.etag
            elif sc.send_last_modified:
                try:
                    from email.utils import parsedate_to_datetime
                    want_dt = parsedate_to_datetime(ir)
                    cur_dt = parsedate_to_datetime(formatdate(os.path.getmtime(file_path), usegmt=True))
                    match = want_dt is not None and want_dt == cur_dt
                except (TypeError, ValueError, OSError):
                    match = False
            if not match:
                range_header = None
        if range_header and sc.mode == "ranges":
            m = re.match(r"bytes=(\d*)-(\d*)$", range_header.strip())
            if m and (m.group(1) or m.group(2)):
                if m.group(1) == "":
                    n = int(m.group(2))
                    start = max(0, size - n)
                    end = size - 1
                else:
                    start = int(m.group(1))
                    end = int(m.group(2)) if m.group(2) else size - 1
                end = min(end, size - 1)
                if start >= size:
                    self.send_response(416)
                    self.send_header("Content-Range", "bytes */%d" % size)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return

        if size == 0:
            self.send_response(200)
            self._meta_headers(sc, file_path)
            self.send_header("Content-Length", "0")
            if not sc.keepalive:
                self.send_header("Connection", "close")
            self.end_headers()
            return

        if start is not None and sc.mode == "ranges":
            spec = sc.range_faults.get(start) if range_header.strip() != "bytes=0-0" else None
            if spec:
                with sc.lock:
                    hit = sc.fault_hits.get(start, 0)
                    sc.fault_hits[start] = hit + 1
                times = int(spec.get("times", 1))
                if times < 0 or hit < times:
                    stall = float(spec.get("stall", 0) or 0)
                    status = int(spec.get("status", 206 if stall else 500))
                    self.send_response(status)
                    if status == 206:
                        self._meta_headers(sc, file_path)
                        self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, size))
                        self.send_header("Content-Length", str(end - start + 1))
                        self.send_header("Accept-Ranges", "bytes")
                    else:
                        self.send_header("Content-Length", "0")
                    if spec.get("retry_after") is not None:
                        self.send_header("Retry-After", str(spec["retry_after"]))
                    if not sc.keepalive:
                        self.send_header("Connection", "close")
                    self.end_headers()
                    if stall:
                        try:
                            n0 = min(int(spec.get("stall_bytes", 4096)), end - start + 1)
                            with open(file_path, "rb") as f:
                                f.seek(start)
                                self.wfile.write(f.read(n0))
                            self.wfile.flush()
                            time.sleep(stall)
                        except (BrokenPipeError, ConnectionResetError, OSError):
                            pass
                    return
            fault = False
            with sc.lock:
                if start in sc.fault_ranges:
                    sc.attempts[start] = sc.attempts.get(start, 0) + 1
                    if sc.attempts[start] == 1:
                        fault = True
            length = end - start + 1
            self.send_response(200 if sc.range_status_200 else 206)
            self._meta_headers(sc, file_path)
            self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, size))
            self.send_header("Content-Length", str(length))
            self.send_header("Accept-Ranges", "bytes")
            if not sc.keepalive:
                self.send_header("Connection", "close")
            self.end_headers()
            if head:
                return
            with open(file_path, "rb") as f:
                f.seek(start)
                self._stream(f, max(1, length // 2) if fault else length, drop=fault)
            return

        if sc.mode == "chunked":
            self.send_response(200)
            self._meta_headers(sc, file_path)
            self.send_header("Transfer-Encoding", "chunked")
            if not sc.keepalive:
                self.send_header("Connection", "close")
            self.end_headers()
            if head:
                return
            t0 = time.perf_counter()
            sent = 0
            with open(file_path, "rb") as f:
                while True:
                    data = f.read(65536)
                    if not data:
                        break
                    try:
                        self.wfile.write(b"%x\r\n" % len(data) + data + b"\r\n")
                        self.wfile.flush()
                    except (BrokenPipeError, ConnectionResetError):
                        return
                    sent += len(data)
                    self._pace(t0, sent)
            try:
                self.wfile.write(b"0\r\n\r\n")
                self.wfile.flush()
            except (BrokenPipeError, ConnectionResetError):
                pass
            return

        # Plain 200 with the whole body (norange mode or no Range header).
        self.send_response(200)
        self._meta_headers(sc, file_path)
        self.send_header("Content-Length", str(size))
        if not sc.keepalive:
            self.send_header("Connection", "close")
        self.end_headers()
        if head:
            return
        with open(file_path, "rb") as f:
            self._stream(f, size)

    def _meta_headers(self, sc, file_path=None):
        if sc.disposition:
            self.send_header("Content-Disposition", sc.disposition)
        if sc.content_type:
            self.send_header("Content-Type", sc.content_type)
        if sc.etag:
            self.send_header("ETag", sc.etag)
        if sc.send_last_modified and file_path:
            try:
                self.send_header("Last-Modified", formatdate(os.path.getmtime(file_path), usegmt=True))
            except OSError:
                pass

    def _stream(self, f, n, drop=False):
        sc = self.server.scenario
        if sc.cut_bytes and n > sc.cut_bytes:
            n = sc.cut_bytes  # simulate a flaky link that drops the connection mid-body
        t0 = time.perf_counter()
        sent = 0
        while sent < n:
            chunk = f.read(min(32768, n - sent))
            if not chunk:
                break
            try:
                self.wfile.write(chunk)
                self.wfile.flush()
            except (BrokenPipeError, ConnectionResetError):
                return
            sent += len(chunk)
            with sc.lock:
                sc.bytes_sent += len(chunk)
            if sent < n or not sc.exact_inflight:
                self._pace(t0, sent)
        # drop=True simply returns early: Connection: close makes the client
        # observe a short body, exactly what a flaky network looks like.

    def _pace(self, t0, sent):
        """Absolute-schedule throttling: keeps the average rate accurate even
        with the coarse (~15 ms) Windows timer granularity."""
        sc = self.server.scenario
        if sc.throttle > 0:
            target = sent / sc.throttle
            now = time.perf_counter() - t0
            if target > now:
                time.sleep(target - now)
