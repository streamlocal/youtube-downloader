from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit
import json
import re
import shutil
import socket
import sys
import threading
import time

root = Path(sys.argv[1])
sent_drop = False
lock = threading.Lock()

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        global sent_drop
        name = urlsplit(self.path).path.lstrip("/")
        if name not in {"video.mp4", "audio.m4a"}:
            self.send_error(404)
            return
        path = root / name
        mode = (root / "mode").read_text().strip()
        fail_after = False
        if mode == "drop" and name == "audio.m4a":
            with lock:
                if sent_drop:
                    self.send_error(503)
                    return
                sent_drop = True
                fail_after = True
        length = path.stat().st_size
        range_header = self.headers.get("Range")
        parsed = re.fullmatch(r"bytes=(\d+)-", range_header or "")
        first = int(parsed[1]) if parsed and mode != "reject" else 0
        if first >= length:
            self.send_error(416)
            return
        print(f"{mode} {name}: Range={range_header} sent-from={first}", flush=True)
        self.send_response(206 if first else 200)
        self.send_header("Content-Type", "video/mp4" if name.endswith(".mp4") else "audio/mp4")
        self.send_header("Content-Length", str(length - first))
        if mode != "reject":
            self.send_header("Accept-Ranges", "bytes")
        if first:
            self.send_header("Content-Range", f"bytes {first}-{length - 1}/{length}")
        self.end_headers()
        try:
            with path.open("rb") as source:
                source.seek(first)
                if fail_after:
                    self.wfile.write(source.read(245760))
                    self.wfile.flush()
                    self.connection.shutdown(socket.SHUT_RDWR)
                    self.close_connection = True
                elif mode in {"slow", "reject"}:
                    while chunk := source.read(32768):
                        self.wfile.write(chunk)
                        time.sleep(.045)
                else:
                    shutil.copyfileobj(source, self.wfile)
        except (BrokenPipeError, ConnectionResetError):
            pass
    def log_message(self, *args):
        pass

server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
base = f"http://127.0.0.1:{server.server_port}"
page = "https://www.youtube.com/watch?v=aqz-KE-bpKQ"
video_size = (root / "video.mp4").stat().st_size
audio_size = (root / "audio.m4a").stat().st_size
fixture = {
    "id": "aqz-KE-bpKQ", "title": "Resume fixture", "extractor": "generic",
    "extractor_key": "Generic", "webpage_url": page, "duration": 24, "uploader": "Downloader verification",
    "formats": [
        {"format_id": "135", "url": base + "/video.mp4", "protocol": "http", "width": 854, "height": 480,
         "vcodec": "mp4v", "acodec": "none", "ext": "mp4", "fps": 24, "filesize": video_size},
        {"format_id": "136", "url": base + "/video.mp4", "protocol": "http", "width": 1280, "height": 720,
         "vcodec": "mp4v", "acodec": "none", "ext": "mp4", "fps": 24, "filesize": video_size},
        {"format_id": "140", "url": base + "/audio.m4a", "protocol": "http", "vcodec": "none",
         "acodec": "mp4a.40.2", "ext": "m4a", "abr": 96, "filesize": audio_size},
    ],
}
(root / "info.json").write_text(json.dumps(fixture))
print("Fixture listening on", base, flush=True)
server.serve_forever()
