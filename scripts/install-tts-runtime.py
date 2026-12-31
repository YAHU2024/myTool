"""Prepare the private Windows x64 speech runtime without installing into system Python."""

import hashlib
import json
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOCK = Path(__file__).with_name("tts-runtime.lock.json")
RUNTIME = ROOT / "tts-runtime"
CACHE = ROOT / ".build-output" / "tts-downloads"


def fetch(url, digest):
    path = CACHE / url.rsplit("/", 1)[1]
    if path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == digest:
        return path
    print("Downloading", path.name, flush=True)
    with urllib.request.urlopen(url, timeout=90) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"SHA-256 mismatch for {path.name}")
    path.write_bytes(data)
    return path


def check(runtime):
    if (runtime / LOCK.name).read_bytes() != LOCK.read_bytes():
        raise SystemExit("Runtime lock changed. Move the previous tts-runtime aside and run again.")
    subprocess.run([str(runtime / "python.exe"), "-I", "-B", "-c",
                    "import edge_tts, aiohttp, ssl, sys; assert sys.version_info[:3] == (3,14,11)"],
                   check=True)


def main():
    CACHE.mkdir(parents=True, exist_ok=True)
    if RUNTIME.exists():
        check(RUNTIME)
        return
    with tempfile.TemporaryDirectory(dir=CACHE) as staging:
        runtime = Path(staging) / "tts-runtime"
        for url, digest in json.loads(LOCK.read_text(encoding="utf-8")).items():
            archive = fetch(url, digest)
            if archive.name.endswith(".tar.gz"):
                # Ship the matching unmodified edge-tts source alongside its license.
                shutil.copyfile(archive, runtime / archive.name)
                continue
            with zipfile.ZipFile(archive) as package:
                if archive.suffix == ".whl":
                    # These locked wheels install entirely under site-packages.
                    if any(".data/" in entry for entry in package.namelist()):
                        raise ValueError(f"Unsupported wheel layout: {archive.name}")
                    package.extractall(runtime / "packages")
                else:
                    package.extractall(runtime)
        with (runtime / "python314._pth").open("a", encoding="ascii") as paths:
            paths.write("\npackages\n")
        shutil.copyfile(LOCK, runtime / LOCK.name)
        check(runtime)
        runtime.rename(RUNTIME)


if __name__ == "__main__":
    main()
