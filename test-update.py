import argparse
import hashlib
import json
import shutil
import subprocess
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import mkdtemp


ASSET = "FastFoodTrainer.exe"
ROOT = Path(__file__).resolve().parents[1]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def wait_for(log, messages):
    deadline = time.monotonic() + 55
    content = ""
    while time.monotonic() < deadline:
        if log.exists():
            content = log.read_text(encoding="utf-8")
            if all(message in content for message in messages):
                return content
        time.sleep(0.1)
    raise AssertionError(f"Messages manquants {messages}\n{content}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--github", action="store_true")
    parser.add_argument("--test-directory", type=Path)
    args = parser.parse_args()
    first = ROOT / ("github-v1" if args.github else "build-v1") / ASSET
    second = ROOT / ("github-v2" if args.github else "build-v2") / ASSET
    first_hash, second_hash = digest(first), digest(second)
    assert first_hash != second_hash
    root = Path(mkdtemp(prefix="FastFoodTrainer-UpdateVerification-", dir=args.test_directory))
    counters = {}
    state = {}

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            counters[self.path] = counters.get(self.path, 0) + 1
            if self.path == "/releases/latest":
                metadata = {
                    "tag_name": state["version"], "draft": False, "prerelease": False,
                    "assets": [{
                        "name": ASSET, "state": "uploaded", "digest": "sha256:" + state["hash"],
                        "size": second.stat().st_size,
                        "browser_download_url": f"http://127.0.0.1:18379/{ASSET}",
                    }],
                }
                payload = json.dumps(metadata).encode()
                self.send_response(200)
                self.send_header("Content-Length", str(len(payload)))
                self.end_headers()
                self.wfile.write(payload)
            elif self.path == "/" + ASSET:
                self.send_response(200)
                self.send_header("Content-Length", str(second.stat().st_size))
                self.end_headers()
                with second.open("rb") as payload:
                    shutil.copyfileobj(payload, self.wfile)
            else:
                self.send_error(404)

        def log_message(self, *_):
            pass

    def run_case(label, version, published_hash, final_hash, messages, downloads):
        destination = root / label
        destination.mkdir()
        target = destination / ASSET
        shutil.copyfile(first, target)
        assert digest(target) == first_hash
        state.update(version=version, hash=published_hash)
        counters.clear()
        with subprocess.Popen([str(target), "--test-run"], cwd=destination) as parent:
            assert parent.wait(timeout=55) == 0
        trace = wait_for(destination / "launcher.log", messages)
        assert target.is_file() and digest(target) == final_hash
        if not args.github:
            assert counters.get("/" + ASSET, 0) == downloads, counters
        print(f"{label} | SHA-256 final {final_hash}\n{trace}", flush=True)

    if args.github:
        run_case("github", "v0.1.1", second_hash, second_hash,
                 ["Launcher démarré 0.1.0", "Launcher démarré 0.1.1", "Installée 0.1.1"], 0)
    else:
        with ThreadingHTTPServer(("127.0.0.1", 18379), Handler) as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            run_case("remplacement", "v0.1.1", second_hash, second_hash,
                     ["Launcher démarré 0.1.0", "Launcher démarré 0.1.1", "Installée 0.1.1"], 1)
            run_case("empreinte-invalide", "v0.1.1", "0" * 64, first_hash,
                     ["l’empreinte SHA-256 du téléchargement est incorrecte"], 1)
            run_case("restauration", "v0.1.2", second_hash, first_hash,
                     ["n’a pas confirmé le démarrage", "Version restaurée 0.1.0"], 1)
            run_case("version-egale", "v0.1.0", second_hash, first_hash,
                     ["Aucune version plus récente disponible"], 0)
            server.shutdown()
    print("Binaire initial :", first_hash)
    print("Binaire cible :", second_hash)
    print("Journaux :", root)


if __name__ == "__main__":
    main()
