import argparse
from pathlib import Path

from build import MODS, pins, run, write_json


def prepare(workspace, native):
    revisions = pins(workspace)
    sdk = native / "sdk"
    for component in ("platform", *MODS):
        target = native / "build" / component
        options = ["-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded"] if component == "platform" else [f"-DCMAKE_PREFIX_PATH={sdk}"]
        run("cmake", "-S", workspace / ("vector-mod-" + component), "-B", target,
            "-G", "Visual Studio 17 2022", "-A", "Win32", *options)
        run("cmake", "--build", target, "--config", "Release", "--parallel", "4")
        run("ctest", "--test-dir", target, "-C", "Release", "--output-on-failure")
        if component == "platform":
            run("cmake", "--install", target, "--config", "Release", "--prefix", sdk)
    if pins(workspace) != revisions:
        raise ValueError("Source revisions changed during the native build.")
    write_json(native / "pins.json", revisions)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--workspace", type=Path, required=True)
    parser.add_argument("--native", type=Path, required=True)
    args = parser.parse_args()
    prepare(args.workspace.resolve(), args.native.resolve())