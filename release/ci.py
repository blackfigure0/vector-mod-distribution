import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

from build import ROOT, SETUP, pins, revision, run, sha


def bundle(workspace, output, destination, signed):
    manifest = json.loads((output / "release.json").read_bytes())
    components = pins(workspace)
    if manifest["revisions"] != components or manifest["distribution"] != revision(ROOT):
        raise ValueError("Checkouts changed after assembly")
    destination.mkdir()
    artifacts = [SETUP]
    if signed:
        artifacts.extend(["update.v1", f"Vector-{manifest['version']}.zip"])
    for name in artifacts:
        if sha(output / name) != manifest["artifacts"][name]:
            raise ValueError(f"Unexpected digest for {name}")
        shutil.copyfile(output / name, destination / name)
    shutil.copyfile(output / "release.json", destination / "release.json")
    for repo, commit in {**components, ROOT.name: manifest["distribution"]}.items():
        archive = destination / (repo + "-source.zip")
        run("git", "-C", workspace / repo, "archive", "--format=zip", "--prefix=" + repo + "/",
            "--output", archive, commit)
        with zipfile.ZipFile(archive) as source:
            if source.comment.decode() != commit or source.testzip() is not None:
                raise ValueError(f"Unexpected source archive for {repo}")
    lines = [f"{sha(file)}  {file.name}" for file in sorted(destination.iterdir())]
    (destination / "SHA256SUMS.txt").write_bytes("\n".join(lines).encode("ascii"))


def assemble(work, version, origin, signed):
    workspace = ROOT.parent
    output = work / "installer"
    native = work / "native"
    client, = (work / "package/dist").glob("*.vmod")
    command = [sys.executable, "-B", ROOT / "release/build.py", "--workspace", workspace,
               "--native", native, "--client", client, "--pins", native / "pins.json",
               "--nsis", work / "nsis-3.13", "--output", output, "--version", version,
               "--master-url", origin]
    with tempfile.TemporaryDirectory() as temporary:
        if signed:
            pem = os.environ.pop("VECTOR_UPDATE_KEY", "")
            if not pem.strip():
                raise ValueError("The signing key is missing")
            key = Path(temporary) / "signing.pem"
            key.write_bytes(pem.encode("ascii"))
            command.extend(["--update-feed", "https://github.com/blackfigure0/vector-mod-distribution",
                            "--update-key", key])
        else:
            command.extend(["--test-id", "ci-preview"])
        run(*command)
    bundle(workspace, output, work / "artifacts", signed)


if __name__ == "__main__":
    assemble(Path(os.environ["BUILD_DIR"]).resolve(), os.environ["PRODUCT_VERSION"],
             os.environ["MASTER_URL"], os.environ["SIGNED_BUILD"] == "true")