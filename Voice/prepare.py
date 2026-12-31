#!/usr/bin/env python3
"""Prepare the pinned Apple Silicon voice assets, or copy prepared assets to a Mac export."""
import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import tempfile
import urllib.request

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
DATA = ROOT / "App/VoiceData"
PINS = json.loads((HERE / "pins.json").read_text())


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest() if hasattr(hashlib, "file_digest") else hashlib.sha256(stream.read()).hexdigest()


def download(url, path, expected):
    path.parent.mkdir(parents=True, exist_ok=True)
    with urllib.request.urlopen(url, timeout=60) as source, path.open("wb") as output:
        shutil.copyfileobj(source, output)
    if digest(path) != expected:
        raise RuntimeError(f"Checksum mismatch: {path.name}")


def checked_models():
    for model in PINS["models"]:
        path = DATA / model["uncompressed_file"]
        if not path.is_file() or digest(path) != model["uncompressed_sha256"]:
            raise RuntimeError("Voice models are missing or changed. Run python3 Voice/prepare.py first.")


def prepare():
    if platform.system() != "Darwin" or platform.machine() != "arm64":
        raise RuntimeError("This voice build requires macOS on Apple Silicon; typed input works on other platforms.")
    if not shutil.which("cargo"):
        raise RuntimeError("Rust/Cargo is required to prepare voice assets. The validated version is 1.88.0; add it to PATH.")
    DATA.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="nrtk-voice-") as temporary:
        work = Path(temporary)
        source = work / "source"
        for item in PINS["source_files"]:
            url = f"https://raw.githubusercontent.com/dkaraush/tinyasr/{PINS['source_revision']}/{item['path']}"
            download(url, source / item["path"], item["sha256"])
        for model in PINS["models"]:
            packed = work / model["file"]
            url = f"https://huggingface.co/TelegramMessenger/TinyASR/resolve/{PINS['hf_revision']}/models/{model['file']}"
            download(url, packed, model["sha256"])
            raw = work / model["uncompressed_file"]
            with gzip.open(packed, "rb") as inp, raw.open("wb") as out:
                shutil.copyfileobj(inp, out)
            if digest(raw) != model["uncompressed_sha256"]:
                raise RuntimeError(f"Uncompressed checksum mismatch: {raw.name}")
            shutil.copyfile(raw, DATA / raw.name)
        env = os.environ.copy()
        env["CARGO_HOME"] = str(work / "cargo-home")
        subprocess.run(["cargo", "rustc", "--offline", "--release", "--features", "c-api", "--lib",
                        "--crate-type", "cdylib", "--target", "aarch64-apple-darwin", "--target-dir", str(work / "target"),
                        "--", "-C", "link-arg=-Wl,-install_name,@rpath/libtinyasr.dylib"],
                       cwd=source, env=env, check=True)
        library = work / "target/aarch64-apple-darwin/release/libtinyasr.dylib"
        subprocess.run(["codesign", "--force", "--sign", "-", str(library)], check=True)
        shutil.copyfile(library, DATA / library.name)
        capture = DATA / "libnrtk_capture.dylib"
        subprocess.run(["clang", "-dynamiclib", "-fobjc-arc", "-fblocks", "-O2", "-arch", "arm64",
                        "-mmacosx-version-min=11.0", "-framework", "Foundation", "-framework", "AVFoundation",
                        "-framework", "AVFAudio", "-Wl,-install_name,@rpath/libnrtk_capture.dylib",
                        str(HERE / "MacCapture.m"), "-o", str(capture)], check=True)
        subprocess.run(["codesign", "--force", "--sign", "-", str(capture)], check=True)
    for license in (HERE / "licenses").iterdir():
        shutil.copyfile(license, DATA / license.name)
    print(f"Voice assets prepared: {DATA}")


def package(bundle):
    checked_models()
    contents = bundle.resolve() / "Contents"
    if not (contents / "MacOS").is_dir():
        raise RuntimeError("Choose an existing exported .app bundle.")
    native, models = contents / "Frameworks", contents / "Resources/Voice"
    native.mkdir(exist_ok=True)
    models.mkdir(parents=True, exist_ok=True)
    libraries = ["libtinyasr.dylib", "libnrtk_capture.dylib"]
    for name in libraries:
        if not (DATA / name).is_file():
            raise RuntimeError("Native voice library missing. Run python3 Voice/prepare.py first.")
        shutil.copyfile(DATA / name, native / name)
    for model in PINS["models"]:
        shutil.copyfile(DATA / model["uncompressed_file"], models / model["uncompressed_file"])
    for license in (HERE / "licenses").iterdir():
        shutil.copyfile(license, models / license.name)
    print("Voice assets copied. Sign the complete app after this step.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, help="Only copy already prepared assets into an exported .app; no download/build")
    args = parser.parse_args()
    try:
        package(args.bundle) if args.bundle else prepare()
    except (OSError, RuntimeError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Voice preparation failed: {error}\n")
