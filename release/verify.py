import json
import ctypes
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid
import winreg

import build


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def shell_folder(identifier):
    value = ctypes.create_unicode_buffer(260)
    require(ctypes.windll.shell32.SHGetFolderPathW(None, identifier, None, 0, value) == 0,
            "Cannot resolve Windows shortcut folder")
    return Path(value.value)


def shortcut_target(path):
    def guid(value):
        return (ctypes.c_ubyte * 16).from_buffer_copy(uuid.UUID(value).bytes_le)

    def method(pointer, index, *arguments):
        table = ctypes.cast(pointer, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
        return ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, *arguments)(table[index])

    require(ctypes.windll.ole32.CoInitialize(None) >= 0, "Cannot initialize Windows Shell")
    shell, persist = ctypes.c_void_p(), ctypes.c_void_p()
    try:
        require(ctypes.windll.ole32.CoCreateInstance(guid("00021401-0000-0000-c000-000000000046"), None, 1,
                guid("000214f9-0000-0000-c000-000000000046"), ctypes.byref(shell)) == 0, "Cannot open Unicode Shell link")
        require(method(shell, 0, ctypes.c_void_p, ctypes.c_void_p)(shell,
                guid("0000010b-0000-0000-c000-000000000046"), ctypes.byref(persist)) == 0, "Cannot load Shell link")
        require(method(persist, 5, ctypes.c_wchar_p, ctypes.c_uint)(persist, str(path), 0) == 0, "Cannot read shortcut")
        require(method(shell, 19, ctypes.c_void_p, ctypes.c_uint)(shell, None, 49) == 0, "Cannot resolve shortcut")
        target = ctypes.create_unicode_buffer(1024)
        require(method(shell, 3, ctypes.c_wchar_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_uint)(
                shell, target, len(target), None, 4) == 0, "Cannot read shortcut target")
        return Path(target.value)
    finally:
        if persist.value:
            method(persist, 2)(persist)
        if shell.value:
            method(shell, 2)(shell)
        ctypes.windll.ole32.CoUninitialize()


def execute(command, game, success=True):
    if isinstance(command, list) and str(command[-1]).startswith("/D="):
        command = subprocess.list2cmdline(command[:-1]) + " " + command[-1]
    with tempfile.TemporaryDirectory(prefix="vector-setup-check-") as temporary:
        failure = Path(temporary) / "error.txt"
        env = os.environ | {"VECTOR_SETUP_GAME": str(game), "VECTOR_SETUP_ERROR_LOG": str(failure)}
        result = subprocess.run(command, env=env, capture_output=True, timeout=90)
        message = failure.read_text(encoding="utf-16") if failure.exists() else str(result.stderr)
        require((result.returncode == 0) == success, f"Unexpected exit {result.returncode}: {command} {message}")


def check_installation(root, output, game, name, version):
    slot = (root / "active.txt").read_text()
    require(slot in ("A", "B"), "Invalid active release")
    release = root / slot
    record = json.loads((output / "release.json").read_bytes())
    require(record["version"] == version, "Incorrect product version")
    require(build.sha(root / build.PRODUCT) == record["artifacts"][build.PRODUCT], "Product EXE mismatch")
    require(Path((root / "data/game.txt").read_text(encoding="utf-16")) == game, "Selected game changed")
    installed = json.loads((release / "release.json").read_bytes())
    require(installed["distribution"] == build.revision(build.ROOT), "Incorrect distribution revision")
    require(build.sha(release / "licenses/VectorDistribution.LICENSE") == build.sha(build.ROOT / "LICENSE"),
            "Missing or incorrect distribution license")
    require(all(record[key] == value for key, value in installed.items()), "Installed release does not match")
    actual = build.inventory(release)
    for extra in ("release.json", "payload.sha256", "mods/vector.appearance/resources/preview.bin"):
        del actual[extra]
    require(actual == {**record["sha256"], **build.generated_files(release / "mods/vector.multiplayer")}, "Unexpected installed payload")
    identity = name.replace("Vector Mod ", "Vector Multiplayer ", 1)
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\" + identity) as key:
        require(winreg.QueryValueEx(key, "DisplayName")[0] == name, "Incorrect product name")
        require(winreg.QueryValueEx(key, "DisplayVersion")[0] == version, "Incorrect uninstall registration")
        require(Path(winreg.QueryValueEx(key, "InstallLocation")[0]) == root, "Incorrect installation path")
    execute([root / build.PRODUCT, "--verify"], game)
    return release


def check_locked(path, setup, game):
    command = (
        "$lock=[IO.File]::Open($env:TEST_LOCK,'Open','ReadWrite','None');"
        "try { $p=Start-Process -FilePath $env:TEST_SETUP -ArgumentList /S -PassThru -Wait -WindowStyle Hidden;"
        "if ($p.ExitCode -ne 1) {throw 'Expected lock refusal'} } finally {$lock.Dispose()}"
    )
    env = os.environ | {"TEST_LOCK": str(path), "TEST_SETUP": str(setup), "VECTOR_SETUP_GAME": str(game)}
    subprocess.run(["powershell.exe", "-NoProfile", "-Command", command], check=True, env=env, timeout=90)


def check_slot_reuse(launcher, release, game):
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        (root / "data").mkdir()
        (root / "data/owner.txt").write_bytes(b"Vector Multiplayer 1")
        slot = root / "B"
        shutil.copytree(release, slot)
        execute([launcher, "--clean-payload", slot], game)
        require(not any(slot.iterdir()), "Generated files prevented reuse of the inactive slot")


def lifecycle(args, game, work):
    args.test_id = "test-" + uuid.uuid4().hex[:12]
    name = "Vector Mod " + args.test_id
    root = Path(os.environ["LOCALAPPDATA"]) / "Programs" / name
    shortcut = shell_folder(2) / (name + ".lnk")
    desktop = shell_folder(16) / (name + ".lnk")
    require(not root.exists() and not shortcut.exists() and not desktop.exists(), "Test installation already exists")
    print("Disposable installation", root, flush=True)
    setup = args.output / build.SETUP
    before = build.inventory(game)
    build.compile_launcher(work / "steam.exe", tests=True)
    build.run(work / "steam.exe", work / "libraries", game, args.native / "sdk")
    build.build(args)
    execute([setup, "/S"], work, False)
    require(not root.exists(), "Invalid selection wrote an installation")
    root.mkdir(parents=True)
    foreign = root / "foreign.txt"
    foreign.write_text("test")
    execute([setup, "/S"], game, False)
    require(foreign.read_text() == "test", "Foreign installation changed")
    foreign.unlink()
    root.rmdir()
    execute([setup, "/S"], game)
    first = check_installation(root, args.output, game, name, args.version)
    check_slot_reuse(root / build.PRODUCT, first, game)
    require(shortcut.is_file(), "Missing shortcut")
    require(desktop.is_file(), "Missing Desktop shortcut")
    data = root / "data"
    profile = data / "profiles/profile-multiplayer"
    settings = [first / "bin/vmod.exe", "--data", data, "--mods", first / "mods", "settings",
                "vector.tweaks", "--profile", "multiplayer", "--set", "fast-loading", "true"]
    build.run(*settings)
    preference = profile / "vector.tweaks.json"
    saved = preference.read_bytes()
    require(json.loads(saved)["fast-loading"] is True, "Missing saved setting")
    (profile / "session.lock").touch()
    for path in (data / "session.lock", profile / "session.lock"):
        check_locked(path, setup, game)
    incomplete = work / "incomplete"
    incomplete.mkdir()
    for image in ("Vector.exe", "Vector.s86"):
        shutil.copyfile(game / image, incomplete / image)
    execute([setup, "/S"], incomplete, False)
    require(first == check_installation(root, args.output, game, name, args.version), "Failed update changed active release")
    runtime = first / "mods/vector.multiplayer/resources/worker/msquic.dll"
    runtime.unlink()
    execute([root / build.PRODUCT, "--verify"], game, False)
    execute([setup, "/S"], game)
    second = check_installation(root, args.output, game, name, args.version)
    require(second != first and preference.read_bytes() == saved, "Repair failed")
    old_manifest = first / "payload.sha256"
    previous_manifest = old_manifest.read_text()
    retired = first / "retired/notice.txt"
    retired.parent.mkdir()
    retired.write_text("previously shipped resource")
    previous_manifest += f"{build.sha(retired)}  retired/notice.txt\n"
    outside = root / "outside.txt"
    outside.write_text("preserve")
    old_manifest.write_text(previous_manifest + f"{build.sha(outside)}  ../outside.txt\n")
    active_before = (root / "active.txt").read_bytes()
    retained = first / "mods/vector.appearance/mod.json"
    retained_before = retained.read_bytes()
    execute([setup, "/S"], game, False)
    require(outside.read_text() == "preserve" and retained.read_bytes() == retained_before,
            "Invalid old manifest deleted files before validation")
    require((root / "active.txt").read_bytes() == active_before, "Invalid old manifest changed the active payload")
    old_manifest.write_text(previous_manifest)
    outside.unlink()
    major, minor, patch = args.version.split(".")
    args.version = f"{major}.{minor}.{int(patch) + 1}"
    build.build(args)
    execute([setup, "/S"], game)
    third = check_installation(root, args.output, game, name, args.version)
    require(third != second and preference.read_bytes() == saved, "Upgrade failed")
    require(not retired.exists() and not retired.parent.exists(), "Upgrade retained retired owned resources")
    note = third / "my-note.txt"
    note.write_text("preserve")
    uninstall = work / "uninstall.exe"
    shutil.copyfile(root / "Uninstall.exe", uninstall)
    execute(f'"{uninstall}" /S _?={root}', game)
    require(not shortcut.exists() and not desktop.exists() and not (root / build.PRODUCT).exists(), "Uninstall failed")
    require(preference.read_bytes() == saved and note.read_text() == "preserve", "Uninstall removed user files")
    require(all(path.is_relative_to(data) or path == note for path in root.rglob("*") if path.is_file()),
            "Owned files survived uninstall")
    require(before == build.inventory(game), "Game or saves changed")
    print("PASS Steam discovery, ownership, failure recovery, locks, reinstall, upgrade and uninstall")
    print("Preserved", len(before), "game files including saves and", len(build.inventory(data)), "user files")
    if root.resolve() == root and root.parent == Path(os.environ["LOCALAPPDATA"]) / "Programs":
        shutil.rmtree(root)


def custom_lifecycle(args, game, work):
    name = "Vector Mod " + args.test_id
    setup = args.output / build.SETUP
    root = work / "Custom folder \u0418\u0433\u0440\u044b" / "Vector Mod"
    shortcuts = [shell_folder(16) / (name + ".lnk"), shell_folder(2) / (name + ".lnk")]
    before = build.inventory(game)
    execute([args.output / build.PRODUCT, "--destination", game.anchor, str(game)], game, False)
    for path in (game, game / "Mod", game.parent):
        execute([setup, "/S", "/D=" + str(path)], game, False)
    foreign = work / "foreign"
    foreign.mkdir()
    (foreign / "keep.txt").write_text("preserve")
    execute([setup, "/S", "/D=" + str(foreign)], game, False)
    require((foreign / "keep.txt").read_text() == "preserve", "Foreign folder changed")
    root.mkdir(parents=True)
    for shortcut in shortcuts:
        require(not shortcut.exists(), "Foreign shortcut collision")
        shortcut.write_text("foreign shortcut")
    execute([setup, "/S", "/D=" + str(root)], game, False)
    require(not (root / "active.txt").exists(), "Shortcut collision wrote installation")
    execute([setup, "/S", "/DESKTOP=0", "/STARTMENU=0", "/D=" + str(root)], game)
    check_installation(root, args.output, game, name, args.version)
    for shortcut in shortcuts:
        require(shortcut.read_text() == "foreign shortcut", "Unselected shortcut changed")
        shortcut.unlink()
    sentinel = root / "data/preserved.txt"
    sentinel.write_text("custom path settings")
    for desktop, start in ((1, 0), (0, 1), (1, 1), (0, 0)):
        execute([setup, "/S", f"/DESKTOP={desktop}", f"/STARTMENU={start}"], game)
        check_installation(root, args.output, game, name, args.version)
        for shortcut, expected in zip(shortcuts, (desktop, start)):
            require(shortcut.is_file() == bool(expected), "Shortcut choice ignored")
            if expected:
                require(shortcut_target(shortcut) == root / build.PRODUCT, "Shortcut targets the wrong installation")
        execute([setup, "/S"], game)
        require([path.exists() for path in shortcuts] == [bool(desktop), bool(start)], "Shortcut choices not remembered")
        require(sentinel.read_text() == "custom path settings", "Repair changed settings")
    execute([setup, "/S", "/D=" + str(work / "different")], game, False)
    execute([setup, "/S", "/DESKTOP=wrong"], game, False)
    for shortcut in shortcuts:
        shortcut.write_text("unrelated shortcut")
    execute([setup, "/S"], game)
    execute([setup, "/S", "/DESKTOP=1", "/STARTMENU=1"], game, False)
    for shortcut in shortcuts:
        require(shortcut.read_text() == "unrelated shortcut", "Repair changed an unowned shortcut")
        shortcut.unlink()
    execute([setup, "/S", "/DESKTOP=1", "/STARTMENU=1"], game)
    uninstall = work / "custom-uninstall.exe"
    shutil.copyfile(root / "Uninstall.exe", uninstall)
    execute(f'"{uninstall}" /S _?={root}', game)
    require(not any(path.exists() for path in shortcuts), "Custom-path uninstall kept shortcuts")
    require(not (root / build.PRODUCT).exists(), "Custom-path uninstaller used the default path")
    require(sentinel.read_text() == "custom path settings", "Custom-path uninstall removed settings")
    require(before == build.inventory(game), "Custom installation changed game files")
    require(root.resolve().is_relative_to(work.resolve()), "Unsafe test cleanup path")
    shutil.rmtree(root)
    print("PASS custom Unicode destination, empty/foreign/game folders, all shortcut combinations, remembered repair and uninstall")


if __name__ == "__main__":
    options = build.arguments()
    sample = Path(os.environ["VECTOR_TEST_GAME"]).resolve(strict=True)
    options.output.mkdir(parents=True, exist_ok=True)
    output = options.output
    options.output = Path(tempfile.mkdtemp(dir=output))
    try:
        lifecycle(options, sample, options.output)
        custom_lifecycle(options, sample, options.output)
    except Exception:
        print("Retained failed fixture:", options.output, flush=True)
        raise
    else:
        require(options.output.resolve().is_relative_to(output.resolve()), "Unsafe fixture cleanup path")
        shutil.rmtree(options.output)