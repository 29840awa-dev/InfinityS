"""Build a release from a freshly published, self-contained Windows client."""
from __future__ import annotations
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import shutil
import subprocess
import sys
import tempfile
from xml.etree import ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT / "Checks"))
from public_files import inspect_file, tracked

LOCK = json.loads((HERE / "inputs.json").read_bytes())
VERSION = LOCK["version"]
NAME = "InfinityS-" + VERSION
DOTNET = LOCK["runtime"]
ALLOWED = set("v2rayN.exe AmazTool.exe TrafficGuard.exe D3DCompiler_47_cor3.dll e_sqlite3.dll libSkiaSharp.dll PenImc_cor3.dll PresentationNative_cor3.dll vcruntime140_cor3.dll wpfgfx_cor3.dll LICENSE NOTICE.md 使用说明.md 功能核对.md".split())


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def download(cache, offline):
    cache.mkdir(exist_ok=True, parents=True)
    for filename, entry in LOCK["downloads"].items():
        path = cache / filename
        if not path.exists() and not offline:
            with tempfile.TemporaryDirectory(dir=cache) as td:
                temp = Path(td) / "download"
                subprocess.run(["curl.exe", "--proto", "=https", "--proto-redir", "=https", "-fsSL",
                                "--retry", "2", "--max-time", "300", "-o", str(temp), entry["url"]], check=True)
                if sha(temp) != entry["sha256"]:
                    raise ValueError(f"digest mismatch: {filename}")
                temp.replace(path)
        if not path.is_file() or sha(path) != entry["sha256"]:
            raise ValueError(f"missing or incorrect cached input: {filename}")
    print(f"PASS: {len(LOCK['downloads'])} locked downloads")


def dependencies(cache, client, release):
    licenses = client / "licenses"
    licenses.mkdir()
    with ZipFile(cache / "base.zip") as z:
        for path in LOCK["includeFromBase"]:
            dest = client / path
            if not dest.resolve().is_relative_to(client / "bin"):
                raise ValueError("unexpected core path")
            dest.parent.mkdir(parents=True, exist_ok=True)
            with z.open("v2rayN-windows-64/" + path) as src, dest.open("xb") as dst:
                shutil.copyfileobj(src, dst)
    with ZipFile(cache / "wintun.zip") as driver:
        if driver.read("wintun/bin/amd64/wintun.dll") != (client / "bin/xray/wintun.dll").read_bytes():
            raise ValueError("Wintun mismatch")
        (licenses / "Wintun.txt").write_bytes(driver.read("wintun/LICENSE.txt"))
    for name in ("xray-src", "sing-src", "mihomo-src", "geo-build", "rules-build", "metadb-build"):
        with ZipFile(cache / (name + ".zip")) as z:
            for item in z.namelist():
                if item.count("/") == 1 and item.endswith(("/LICENSE", "/LICENSE-GPL")):
                    (licenses / (name + "-" + item.split("/")[1] + ".txt")).write_bytes(z.read(item))
    for name in ("xray-src", "sing-src", "mihomo-src", "geo-build", "rules-build", "metadb-build"):
        if not (licenses / (name + "-LICENSE.txt")).is_file():
            raise ValueError("missing license: " + name)
    for filename in LOCK["downloads"]:
        if filename.startswith("spdx-"):
            shutil.copyfile(cache / filename, licenses / filename)
    with ZipFile(release / (NAME + "-dependencies-source.zip"), "x") as z:
        for filename in LOCK["downloads"]:
            if filename.endswith(("-src.zip", "-build.zip")):
                z.write(cache / filename, filename)
        z.write(HERE / "inputs.json", "inputs.json")
        z.write(ROOT / "THIRD_PARTY.md", "THIRD_PARTY.md")
    shutil.copyfile(ROOT / "THIRD_PARTY.md", client / "THIRD_PARTY.md")
    nuget(licenses)


def nuget(licenses):
    packages = {}
    for project in ("v2rayN", "AmazTool"):
        data = json.loads((ROOT / "upstream/v2rayN" / project / "obj/project.assets.json").read_bytes())
        folders = [Path(p) for p in data["packageFolders"]]
        for name, lib in data["libraries"].items():
            if lib["type"] == "package":
                packages[name] = next(p/lib["path"] for p in folders if (p/lib["path"]).is_dir())
        packs = {p["name"]:p["version"] for fw in data["project"]["frameworks"].values()
                 for p in fw.get("downloadDependencies", [])}
        for pack in ("Microsoft.NETCore.App.Runtime.win-x64", "Microsoft.WindowsDesktop.App.Runtime.win-x64"):
            if packs.get(pack) != f"[{DOTNET}, {DOTNET}]":
                raise ValueError("runtime not pinned: " + pack)
            packages[pack + "/" + DOTNET] = next(p/pack.lower()/DOTNET for p in folders if (p/pack.lower()/DOTNET).is_dir())
    notes = []
    for name, path in sorted(packages.items()):
        meta = ET.parse(next(path.glob("*.nuspec"))).find("{*}metadata")
        notes.append("\n" + name + "  https://www.nuget.org/packages/" + name)
        for key in ("copyright", "authors", "license", "licenseUrl", "projectUrl"):
            text = meta.findtext("{*}" + key)
            if text:
                notes.append(key + ": " + text)
        repo = meta.find("{*}repository")
        if repo is not None:
            notes.append("source: " + repo.get("url", "") + " " + repo.get("commit", ""))
        for file in path.iterdir():
            if file.is_file() and file.name.lower().startswith(("license", "copying", "third-party", "notice", "copyright")):
                target = licenses / "nuget" / name.replace("/", "-") / file.name
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(file, target)
    (licenses / "NuGet.txt").write_text("\n".join(notes), encoding="utf-8")
    print(f"PASS: {len(packages)} NuGet / runtime packages indexed")


def installer(cache, stage, files, output):
    installs, deletes, dirs = [], [], set()
    for name in files:
        if not re.fullmatch(r"[\w ./+()-]+", name):
            raise ValueError(f"invalid installer filename: {name}")
        path = PureWindowsPath(name)
        dirs.update(str(p) for p in path.parents if str(p) != ".")
        installs += [f'SetOutPath "$INSTDIR\\{path.parent}"', f'File "${{STAGE}}\\client\\{path}"']
        deletes.append(f'Delete "$INSTDIR\\{path}"')
    deletes += [f'RMDir "$INSTDIR\\{d}"' for d in sorted(dirs, reverse=True)]
    for name, content in [("install", installs), ("uninstall", deletes)]:
        (stage / (name + ".nsh")).write_text("\n".join(content) + "\n", encoding="utf-8-sig")
    with ZipFile(cache / "nsis-3.13.zip") as z:
        z.extractall(stage / "compiler")
    nsis = stage / "compiler/nsis-3.13"
    icon = ROOT / "upstream/v2rayN/v2rayN/Resources/InfinityS.ico"
    subprocess.run([str(nsis / "Bin/makensis.exe"), "/V2", "/INPUTCHARSET", "UTF8",
                    f"/DVERSION={VERSION}", f"/DSTAGE={stage}", f"/DTARGET={output}",
                    f"/DICON={icon}", str(HERE / "setup.nsi")], check=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("stage", type=Path)
    parser.add_argument("cache", type=Path)
    parser.add_argument("--offline", action="store_true")
    opts = parser.parse_args()
    stage, cache = opts.stage.resolve(), opts.cache.resolve()
    client, release = stage / "client", stage / "release"
    if stage.parent != ROOT / "artifacts" or {p.name for p in client.iterdir()} != ALLOWED:
        raise ValueError("not a fresh client build")
    if subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT):
        raise ValueError("commit reviewed changes before publishing")
    sources = tracked()
    download(cache, opts.offline)
    release.mkdir()
    with ZipFile(release / (NAME + "-source.zip"), "x", ZIP_DEFLATED) as z:
        for name in sources:
            z.write(ROOT / name, "InfinityS/" + name)
    dependencies(cache, client, release)
    files = sorted(p.relative_to(client).as_posix() for p in client.rglob("*") if p.is_file())
    hashes = {}
    for name in files:
        path = client / name
        if path.is_symlink() or not path.resolve().is_relative_to(client):
            raise ValueError("invalid staged file")
        inspect_file(name, path.read_bytes(), source=False)
        hashes[name] = sha(path)
    manifest = {"name": "InfinityS", "version": VERSION, "rid": "win-x64", "runtime": DOTNET, "files": hashes}
    files.append("InfinityS.manifest.json")
    (client / files[-1]).write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"PASS: {len(files)} distribution files")
    with ZipFile(release / (NAME + "-windows-x64-portable.zip"), "x", ZIP_DEFLATED, compresslevel=6) as z:
        for name in files:
            z.write(client / name, "InfinityS/" + name)
    installer(cache, stage, files, release / (NAME + "-windows-x64-setup.exe"))
    sums = [f"{sha(p)}  {p.name}\n" for p in sorted(release.iterdir())]
    (release / "SHA256SUMS.txt").write_text("".join(sums), encoding="ascii", newline="\n")
    print("Release:", release)


if __name__ == "__main__":
    main()
