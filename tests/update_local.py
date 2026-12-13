"""Exercise the local update server using a compiled Nolagi build and isolated storage."""
import hashlib
import json
import sys
import tempfile
import threading
from pathlib import Path
from unittest.mock import patch
from urllib.request import Request, ProxyHandler, build_opener

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "server"))
import app


def check_update(executable):
    blob = Path(executable).read_bytes()
    version = app.exe_file_version(blob)
    if not version:
        raise ValueError("No embedded version")
    version = ".".join(version.split(".")[:3])
    client = build_opener(ProxyHandler({}))
    with tempfile.TemporaryDirectory() as tmp, app.ThreadingHTTPServer(("127.0.0.1", 0), app.Handler) as server:
        base = f"http://127.0.0.1:{server.server_port}"
        with patch.multiple(app, DB_PATH=str(Path(tmp) / "test.db"), RELEASES_DIR=tmp,
                            APP_KEY="local-test", PUBLIC_BASE=base):
            app.init_db()
            app.publish_release({"version": version}, {"file": ("Nolagi.exe", blob)})
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                for old in ("1.5.1", "1.7.0", "1.8.0", version, "99.0.0"):
                    req = Request(base + "/api/v1/update?v=" + old, headers={"X-Pckit-Key": "local-test"})
                    with client.open(req, timeout=10) as response:
                        release = json.load(response)["latest"]
                    if old in (version, "99.0.0"):
                        if release is not None:
                            raise AssertionError(f"Unexpected update for {old}")
                        continue
                    if not release or release["version"] != version or release["url"] != base + "/download/Nolagi-" + version + ".exe":
                        raise AssertionError(f"Wrong release for {old}")
                    with client.open(release["url"], timeout=10) as response:
                        downloaded = response.read()
                    if (downloaded != blob or release["size"] != len(blob)
                            or release["sha256"] != hashlib.sha256(downloaded).hexdigest()):
                        raise AssertionError("Update integrity mismatch")
                    print(f"{old} -> {version} OK")
                print("No repeat update or downgrade")
            finally:
                server.shutdown()
                thread.join()


if __name__ == "__main__":
    check_update(sys.argv[1])
