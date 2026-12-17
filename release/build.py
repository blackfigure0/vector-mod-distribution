import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
INSTALLER = ROOT / "installer"
UPDATER = ROOT / "updater"
PRODUCT = "Vector Multiplayer.exe"
SETUP = "VectorMultiplayerSetup.exe"
MODS = ("appearance", "controls", "tweaks")
CLIENT_FILES = {
    "mod.json", "bin/mod.dll", "resources/online-contract.json",
    "resources/worker/vector-multiplayer-worker.exe", "resources/worker/msquic.dll",
    "resources/prepare/expected.sha256", "resources/prepare/package-mode.txt",
    "resources/prepare/runtime/python313._pth",
    "resources/prepare/online-contract.json",
    "resources/prepare/simulation/package.json",
    "resources/prepare/simulation/NOTICE.md",
    "resources/prepare/resources/infection/infected-head.xml",
    "resources/prepare/resources/infection/prepare_game.py",
    "resources/prepare/tools/local_archive.py",
    "resources/prepare/tools/prepare_local_content.py",
    "resources/prepare/tools/prepare_hunter_geometry.py",
    "resources/prepare/tools/prepare_series_sites.py",
    "resources/prepare/tools/prepare_simulation_assets.py",
    "resources/prepare/tools/prepare_simulation_bundle.py",
    "resources/prepare/tools/prepare_simulation_level.py",
    "resources/prepare/tools/simulation_trigger_templates.py",
    "resources/prepare/runtime/python.exe",
    "resources/prepare/runtime/python313.dll",
    "resources/prepare/runtime/python3.dll",
    "resources/prepare/runtime/vcruntime140.dll",
    "resources/prepare/runtime/vcruntime140_1.dll",
    "resources/prepare/runtime/LICENSE.txt",
    "resources/prepare/runtime/pyexpat.pyd",
    "resources/prepare/runtime/_elementtree.pyd",
    "resources/prepare/runtime/_lzma.pyd",
    "resources/prepare/runtime/python313.zip",
    "resources/prepare/runtime/_bz2.pyd",
    "resources/prepare/runtime/unicodedata.pyd",
    "resources/prepare/runtime/select.pyd",
    "resources/ui/player.png", "resources/ui/player-opacity.png",
    "resources/ui/discord.png", "resources/licenses/Discord.NOTICE",
    "resources/licenses/VectorMultiplayer.LICENSE", "resources/licenses/MsQuic.LICENSE",
    "resources/licenses/MsQuic.NOTICES", "resources/licenses/nlohmann-json.LICENSE",
    "resources/licenses/miniz.LICENSE", "resources/licenses/cpp-httplib.LICENSE", "resources/locales/eng.json",
}


def run(*command):
    subprocess.run(command, check=True)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, sort_keys=True), encoding="utf-8")


def inventory(root):
    return {path.relative_to(root).as_posix(): sha(path) for path in sorted(root.rglob("*")) if path.is_file()}


def generated_files(root):
    lines = (root / "resources/prepare/expected.sha256").read_text(encoding="ascii").splitlines()
    result = {}
    for line in lines:
        if not re.fullmatch(r"[a-f0-9]{64}  mods/vector\.multiplayer/resources/"
                            r"(motion/(catalog\.json|clips\.bin|macros\.json)|worker/hunter_(geometry|immunity)\.json|"
                            r"infection/infected\.(xml|dz)|simulation/(manifest\.json|catalog\.json|NOTICE\.md|"
                            r"clips/[a-zA-Z0-9_-]+\.bin|levels/[A-Z0-9_]+\.json))", line):
            raise ValueError(f"Invalid generated file entry: {line}")
        name = line[66:]
        if name in result:
            raise ValueError(f"Duplicate generated file: {name}")
        result[name] = line[:64]
    return result


def validate_client(root, master_url):
    files = inventory(root)
    missing = CLIENT_FILES - files.keys()
    unexpected = [name for name in files.keys() - CLIENT_FILES
                  if not re.fullmatch(r"resources/locales/(?:[a-z0-9]+\.json|README\.md)", name)]
    if missing or unexpected:
        raise ValueError(f"Unexpected client package. Missing {sorted(missing)}, unexpected {sorted(unexpected)}")
    contract = json.loads((root / "resources/online-contract.json").read_bytes())
    expected = generated_files(root)
    for name in ("motion/catalog.json", "motion/clips.bin", "worker/hunter_geometry.json", "worker/hunter_immunity.json"):
        if expected["mods/vector.multiplayer/resources/" + name] != contract["files"][name]:
            raise ValueError(f"Client resource differs from contract: {name}")
    settings = json.loads((root / "mod.json").read_bytes())["settings"]
    if "master-url" in settings or "nickname" in settings:
        raise ValueError("This client still uses configurable connection settings.")
    validate_master(root / "bin/mod.dll", master_url)
    for key, setting in settings.items():
        if re.search(r"token|secret|password|invite|credential", key, re.I) and setting.get("default"):
            raise ValueError(f"Private client default: {key}")
    return contract


def validate_master(module, origin):
    match = re.fullmatch(r"https://[A-Za-z0-9.-]+(?::([0-9]{1,5}))?/?", origin)
    if not match or (match[1] and not 1 <= int(match[1]) <= 65535):
        raise ValueError("Supply the public HTTPS master origin without credentials.")
    if origin.removesuffix("/").encode("ascii") + b"\0" not in module.read_bytes():
        raise ValueError("Build the client with the requested public HTTPS master origin, without credentials.")


def compile_launcher(output, tests=False, trust=None):
    compiler = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework/v4.0.30319/csc.exe"
    options = ["/target:exe", "/main:SteamTests", INSTALLER / "SteamTests.cs"] if tests else ["/target:winexe"]
    if trust:
        options.append("/resource:" + str(trust) + ",trust.txt")
    run(compiler, "/reference:System.IO.Compression.dll", "/reference:System.Web.Extensions.dll", "/nologo", "/warnaserror+", "/optimize+", "/utf8output", f"/out:{output}",
        *options, INSTALLER / "Launcher.cs", INSTALLER / "GameFolder.cs", UPDATER / "Updates.cs", UPDATER / "ReleaseFeed.cs")


def revision(repo):
    if subprocess.check_output(["git", "-C", repo, "status", "--porcelain"]):
        raise ValueError(f"Build from a clean checkout: {repo}")
    return subprocess.check_output(["git", "-C", repo, "rev-parse", "HEAD"], text=True).strip()


def pins(workspace):
    return {"vector-mod-" + name: revision(workspace / ("vector-mod-" + name))
            for name in ("platform", *MODS, "multiplayer")}


def assemble(args, payload):
    sdk = args.native / "sdk"
    vmod = sdk / "bin/vmod.exe"
    revisions = json.loads(args.pins.read_bytes())
    if set(revisions) != {"vector-mod-" + name for name in (*MODS, "platform", "multiplayer")} or not all(
            re.fullmatch("[0-9a-f]{40}", value) for value in revisions.values()):
        raise ValueError("Supply the five component commit IDs.")
    if revisions != pins(args.workspace):
        raise ValueError("Component revisions changed since the native build.")
    distribution = revision(ROOT)
    binary = payload / "bin"
    binary.mkdir(parents=True)
    for name in ("vmod.exe", "vector-adapter.dll"):
        shutil.copyfile(sdk / "bin" / name, binary / name)
    shutil.copyfile(args.native / "build/appearance/Release/appearance-prepare-preview.exe",
                    binary / "appearance-prepare-preview.exe")
    licenses = payload / "licenses"
    licenses.mkdir()
    for name in ("LICENSE", "LICENSE.MIT", "VectorPlatform.LICENSE"):
        shutil.copyfile(sdk / "share/vmod/licenses" / name, licenses / name)
    shutil.copyfile(ROOT / "LICENSE", licenses / "VectorDistribution.LICENSE")
    shutil.copyfile(args.nsis / "COPYING", licenses / "NSIS.txt")
    shutil.copyfile(args.workspace / "vector-mod-appearance/third_party/lzma/README.md", licenses / "LZMA.txt")
    run(vmod, "--data", payload, "install", args.client)
    client = payload / "mods/vector.multiplayer"
    contract = validate_client(client, args.master_url)
    for name in MODS:
        repo = args.workspace / ("vector-mod-" + name)
        package = payload.parent / (name + ".vmod")
        run(vmod, "pack", repo, "--dll", args.native / f"build/{name}/Release/mod.dll", "--output", package)
        run(vmod, "--data", payload, "install", package)
        root = payload / "mods" / ("vector." + name)
        files = inventory(root)
        allowed = {"mod.json", "bin/mod.dll", "resources/licenses/Project.LICENSE"}
        if name == "controls":
            notice = "resources/licenses/nlohmann-json.LICENSE"
            allowed.add(notice)
            if files.get(notice) != sha(licenses / "LICENSE.MIT"):
                raise ValueError("Controls and the SDK must carry the same nlohmann/json license.")
        if name != "appearance":
            allowed.add(f"resources/ui/{name}.png")
        if not allowed <= files.keys() or any(
                not re.fullmatch(r"resources/locales/(?:[a-z0-9]+\.json|README\.md)", item)
                for item in files.keys() - allowed):
            raise ValueError(f"Unexpected {name} resource inventory. Use clean sources without a generated preview.")
    versions = {path.parent.name: json.loads(path.read_bytes())["version"]
                for path in (payload / "mods").glob("*/mod.json")}
    manifest = {"version": args.version, "revisions": revisions, "distribution": distribution,
                "packages": versions, "online": contract,
                "master_url": args.master_url, "client_sha256": sha(args.client), "sha256": inventory(payload)}
    write_json(payload / "release.json", manifest)
    checksums = "".join(f"{digest}  {name}\n" for name, digest in inventory(payload).items())
    (payload / "payload.sha256").write_text(checksums, encoding="utf-8")
    return manifest


def removal_script(payload, output):
    owned = set(inventory(payload)) | {"mods/vector.appearance/resources/preview.bin"}
    owned.update(generated_files(payload / "mods/vector.multiplayer"))
    dirs = set()
    commands = []
    for name in sorted(owned):
        if not re.fullmatch(r"[a-zA-Z0-9_./-]+", name):
            raise ValueError(f"Unexpected installer path: {name}")
        path = Path(name)
        commands.append(f'!insertmacro RemoveFile "$INSTDIR\\$slot\\{path}"')
        dirs.update(path.parents)
    for directory in sorted(dirs - {Path(".")}, key=lambda item: (-len(item.parts), str(item))):
        commands.append(f'RMDir "$INSTDIR\\$slot\\{directory}"')
    commands.append('RMDir "$INSTDIR\\$slot"')
    (output / "remove.nsh").write_text("\n".join(commands) + "\n", encoding="ascii")


def build(args):
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version) or max(map(int, args.version.split("."))) > 65535:
        raise ValueError("Use a numeric major.minor.patch product version.")
    compiler = args.nsis / "makensis.exe"
    if subprocess.check_output([compiler, "/VERSION"]).strip() != b"v3.13":
        raise ValueError("Use NSIS 3.13.")
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.output) as directory:
        work = Path(directory)
        payload = work / "payload"
        manifest = assemble(args, payload)
        sources = ("installer/Setup.nsi", "installer/Launcher.cs", "installer/GameFolder.cs",
                   "updater/Updates.cs", "updater/ReleaseFeed.cs", "release/update_feed.py",
                   "release/native.py", "release/build.py", "LICENSE")
        manifest["installer_sources"] = {name: sha(ROOT / name) for name in sources}
        from update_feed import emit
        assets = emit(payload, manifest, args)
        compile_launcher(work / PRODUCT, trust=work / "trust.txt" if assets else None)
        removal_script(payload, work)
        flags = []
        if args.test_id:
            if not re.fullmatch("[a-z0-9-]{8,48}", args.test_id):
                raise ValueError("Invalid disposable test ID.")
            flags.append("/DTEST_ID=" + args.test_id)
        run(compiler, "/V2", "/WX", f"/DOUTPUT={work}", f"/DPAYLOAD={payload}",
            f"/DVERSION={args.version}", *flags, INSTALLER / "Setup.nsi")
        if revision(ROOT) != manifest["distribution"] or pins(args.workspace) != manifest["revisions"]:
            raise ValueError("Source revisions changed during assembly.")
        for name in (SETUP, PRODUCT, *assets):
            (work / name).replace(args.output / name)
        manifest["artifacts"] = {name: sha(args.output / name) for name in (SETUP, PRODUCT, *assets)}
        manifest["nsis"] = {"version": "3.13", "compiler_sha256": sha(compiler)}
        write_json(args.output / "release.json", manifest)
        print(manifest["artifacts"])


def arguments():
    parser = argparse.ArgumentParser()
    for name in ("workspace", "native", "client", "pins", "nsis", "output"):
        parser.add_argument("--" + name, type=lambda value: Path(value).resolve(), required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--master-url", required=True)
    parser.add_argument("--test-id")
    parser.add_argument("--update-feed")
    parser.add_argument("--update-key", type=Path)
    parser.add_argument("--openssl", default="openssl")
    return parser.parse_args()


if __name__ == "__main__":
    build(arguments())