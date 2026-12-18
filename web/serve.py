"""Local preview with the same response headers as the static deployment."""
import json
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

PUBLIC = Path(__file__).resolve().parent / "public"
CONFIG = json.loads((PUBLIC / "staticwebapp.config.json").read_text())


class Handler(SimpleHTTPRequestHandler):
    extensions_map = {**SimpleHTTPRequestHandler.extensions_map, **CONFIG["mimeTypes"]}

    def end_headers(self):
        for header, value in CONFIG["globalHeaders"].items():
            self.send_header(header, value)
        super().end_headers()


class Preview(ThreadingHTTPServer):
    # Allow all the browser's parallel asset requests on older Python versions.
    request_queue_size = 64


if __name__ == "__main__":
    with Preview(("127.0.0.1", 4187), partial(Handler, directory=str(PUBLIC))) as server:
        print("DotNative preview at http://127.0.0.1:4187")
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
