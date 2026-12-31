#!/usr/bin/env python3
"""Guarded startup regression: only fake engine/input/authorization classes are compiled into the test library."""
import argparse
import json
import os
from pathlib import Path
import subprocess

here = Path(__file__).resolve().parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--output", type=Path, required=True, help="New private scratch directory, never application assets")
parser.add_argument("--source", type=Path, default=here.parent / "MacCapture.m", help="Native source revision to check")
parser.add_argument("--dotnet", default="dotnet")
args = parser.parse_args()
root = args.output.resolve()
root.mkdir(mode=0o700)  # Refuse to replace any existing assets or proof.
assets = root / "fake-assets"
assets.mkdir()
for name in ["en-ru-uk.tzf", "silero_vad.onnx", "libtinyasr.dylib"]:
    (assets / name).touch()  # File-presence preflight only; this check never invokes ASR.
subprocess.run(["clang", "-dynamiclib", "-fobjc-arc", "-fblocks", "-O2", "-arch", "arm64",
                "-Wall", "-Wextra", "-Werror", "-Wno-unused-parameter",
                "-framework", "Foundation", "-framework", "AVFoundation", "-framework", "AVFAudio",
                "-DNRTK_CAPTURE_SOURCE=" + json.dumps(str(args.source.resolve())),
                str(here / "StartupFake.m"), "-o", str(assets / "libnrtk_capture.dylib")], check=True)
symbols = subprocess.check_output(["nm", "-u", str(assets / "libnrtk_capture.dylib")], text=True)
for hardware_class in ["AVAudioEngine", "AVAudioInputNode", "AVCaptureDevice"]:
    if "_OBJC_CLASS_$_" + hardware_class in symbols:
        raise RuntimeError("Synthetic guard failed: real hardware class reference " + hardware_class)
env = os.environ.copy()
env.update({"DOTNET_CLI_HOME": str(root / "dotnet-home"), "NUGET_PACKAGES": str(root / "nuget"),
            "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false"})
config = root / "NuGet.Config"
config.write_text("<configuration><packageSources><clear /></packageSources></configuration>\n")
subprocess.run([args.dotnet, "build", str(here / "StartupProof.csproj"), "-c", "Release", "--disable-build-servers",
                "--configfile", str(config), "-p:BaseIntermediateOutputPath=" + str(root / "obj") + "/",
                "--output", str(root / "managed")], env=env, check=True)
subprocess.run([args.dotnet, str(root / "managed/StartupProof.dll"), str(assets)], env=env, check=True)
