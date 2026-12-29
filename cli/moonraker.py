"""
Access to the printer through the Moonraker API, shared by the scripts in this folder.
Zero external dependencies (pure Python standard library).
"""

import http.client
import json
import urllib.error
import urllib.request
import uuid

PRINTER_IP = "192.168.78.50"
PRINTER_PORT = 7125
TIMEOUT = 30  # Seconds

class PrinterError(Exception):
    """The printer cannot be reached or has refused a request. The message is ready to be shown."""

    def __init__(self, message, status=None):
        super().__init__(message)
        self.status = status  # HTTP status, when the printer has answered

class Moonraker:
    def __init__(self, host, port):
        self.host = host
        self.port = port

    def get(self, path):
        return read_result(self._request(path))

    def post(self, path, arguments):
        return read_result(self._request(path, json.dumps(arguments).encode("utf-8"), "application/json"))

    def download(self, path):
        """Returns the answer as it is, in bytes."""
        return self._request(path)

    def upload(self, filename, content, root="gcodes"):
        """Saves a file on the printer. The content is in bytes."""
        boundary = uuid.uuid4().hex
        header = (
            f'--{boundary}\r\nContent-Disposition: form-data; name="root"\r\n\r\n{root}\r\n'
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{filename}"\r\n'
            'Content-Type: application/octet-stream\r\n\r\n')
        data = header.encode("utf-8") + content + f"\r\n--{boundary}--\r\n".encode("utf-8")
        self._request("/server/files/upload", data, f"multipart/form-data; boundary={boundary}")

    def run_gcode(self, script):
        self.post("/printer/gcode/script", {"script": script})

    def read_object(self, name):
        """Returns the state of an object of Klipper, which is empty when the printer does not have it."""
        return self.get(f"/printer/objects/query?{name}")["status"].get(name, {})

    def find_running_job(self):
        """Returns the name of the file being printed, also when paused, or None when the printer is free."""
        print_stats = self.read_object("print_stats")
        if print_stats.get("state") not in ("printing", "paused"):
            return None
        return print_stats.get("filename") or "unknown file"

    def _request(self, path, data=None, content_type=None):
        """GET without data, POST with data."""
        request = urllib.request.Request(f"http://{self.host}:{self.port}{path}", data=data)
        if content_type:
            request.add_header("Content-Type", content_type)
        try:
            with urllib.request.urlopen(request, timeout=TIMEOUT) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            raise PrinterError(read_refusal(error), error.code) from error
        except (OSError, http.client.HTTPException) as error:
            reason = getattr(error, "reason", error)
            raise PrinterError(f"cannot reach the printer at {self.host}:{self.port} ({reason})") from error

def read_result(answer):
    try:
        return json.loads(answer)["result"]
    except (ValueError, LookupError, TypeError) as error:
        raise PrinterError("this address does not answer like Moonraker: check --host and --port") from error

def read_refusal(error):
    """Returns the message written by Moonraker, or the HTTP status when there is none."""
    try:
        return json.loads(error.read())["error"]["message"]
    except (OSError, http.client.HTTPException, ValueError, LookupError, TypeError):
        return f"{error.code} {error.reason}"

def add_connection_options(parser):
    parser.add_argument("--host", default=PRINTER_IP, help=f"Address of the printer (default: {PRINTER_IP})")
    parser.add_argument("--port", type=int, default=PRINTER_PORT, help=f"Port of Moonraker (default: {PRINTER_PORT})")
