"""Build the C++17 headless replay used by all Python experiments."""

import json
import os
import shutil
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

NATIVE = Path(__file__).resolve().parents[1] / "cpp_engine"


def build_engine(root):
    root = Path(root)
    root.mkdir(parents=True, exist_ok=True)
    compiler = shutil.which(os.environ.get("CXX", "g++"))
    if compiler is None:
        raise RuntimeError(
            "Install a C++17 GNU-compatible compiler or set CXX to its executable"
        )
    flags = ["-std=c++17", "-O2", "-ffp-contract=off"] + (["-pthread"] if os.name == "posix" else [])
    if os.name == "nt" and "g++" in Path(compiler).name:
        flags.append("-static")
    sources = sorted(NATIVE.glob("*.cpp"))
    inputs = [*sources, *sorted(NATIVE.glob("*.hpp"))]
    settings = {
        "compiler": compiler,
        "version": subprocess.check_output([compiler, "--version"], text=True),
        "flags": flags,
        "sources": [[p.name, p.stat().st_size, p.stat().st_mtime_ns] for p in inputs],
    }
    cache = NATIVE.parents[1] / "build/native_engine"
    cache.mkdir(parents=True, exist_ok=True)
    name = "qf_replay.exe" if os.name == "nt" else "qf_replay"
    for entry in sorted(cache.glob("build-*/inputs.json")):
        binary = entry.parent / name
        if binary.is_file() and json.loads(entry.read_text()) == settings:
            break
    else:
        with TemporaryDirectory(dir=cache) as tmp:
            work = Path(tmp)
            staged = work / "compiled"
            staged.mkdir()
            candidate = staged / name
            subprocess.run([compiler, *flags, *sources, "-o", candidate], check=True)
            subprocess.run([candidate, "--check"], check=True, stdout=subprocess.DEVNULL)
            (staged / "inputs.json").write_text(json.dumps(settings))
            # Publish the completed build together. Other processes may still be running older builds.
            destination = cache / ("build-" + work.name)
            staged.rename(destination)
            binary = destination / name
    checks = subprocess.check_output([binary, "--check"], text=True)
    with TemporaryDirectory(dir=root) as work:
        recorded = Path(work) / "checks.txt"
        recorded.write_text(checks, encoding="utf-8")
        recorded.replace(root / "checks.txt")
    return binary
