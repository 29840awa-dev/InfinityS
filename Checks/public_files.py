"""Fail closed on accidental runtime data; never print the matched value."""
from __future__ import annotations
import hashlib
import os
from pathlib import Path, PurePosixPath
import re
import subprocess

ROOT = Path(__file__).resolve().parents[1]
FORBIDDEN = set(".git .vs .idea .vscode obj artifacts guiconfigs binconfigs guilogs guibackups guibackup guitemps guifonts plusdata logs private backups".split())
SOURCE_ONLY = {".exe", ".dll", ".zip", ".7z", ".msi", ".nupkg"}
SENSITIVE = re.compile(r"(?i)^(?:\.env(?:\..*)?|id_(?:ed25519|rsa)|.*\.(?:sqlite.*|db(?:-.*)?|log|dmp|bak|pem|key|p12|pfx|user|lnk|pdb|rdp))$")
PATTERNS = {
    "home path": rb"(?i)(?:[a-z]:[\\/]+users[\\/]+(?!public[\\/])|/(?:home|Users)/[a-z0-9_-]+/)",
    "private key": rb"-----BEGIN (?:OPENSSH |RSA |EC |DSA )?PRIVATE" + rb" KEY-----",
    "access token": rb"(?:gh[opusr]_[0-9A-Za-z]{28,}|github_pat_[0-9A-Za-z_]{40,}|AKIA[A-Z0-9]{16})",
    "connection URI": rb"(?i)(?:ss|ssr|vmess|vless|trojan|hysteria2|tuic)://[0-9a-z_+/-]{22,}",
    "old brand": rb"(?i)v2rayn[ ._/-]*" + b"plus",
}


def inspect_file(name: str, data: bytes, source=True):
    p = PurePosixPath(name.lower())
    if (p.is_absolute() or ".." in p.parts or ":" in name or "\\" in name or FORBIDDEN.intersection(p.parts)
            or SENSITIVE.fullmatch(p.name) or (source and ("bin" in p.parts or p.suffix in SOURCE_ONLY))):
        raise ValueError(f"unexpected distribution path: {name}")
    # Test source as well as UTF-16 PE string resources. Do not copy machine-specific paths into reports.
    for tag, pattern in PATTERNS.items():
        # Signed third-party PE files carry their own build paths. Check local paths below regardless.
        if not source and p.suffix in {".exe", ".dll"} and tag == "home path":
            continue
        # Only the byte-verified synthetic upstream URI parsing fixture may contain sample links.
        if (tag == "connection URI" and name == "upstream/v2rayN/ServiceLib.Tests/Fmt/ShareUriQueryTests.cs"
                and hashlib.sha256(data.replace(b"\r\n", b"\n")).hexdigest() == "1bf9f4b19f4b4237c6ef4e5b5b7b8d6e702ac1ad541939ae8c8ba383925a904e"):
            continue
        if re.search(pattern, name.encode()) or re.search(pattern, data):
            raise ValueError(f"{tag}: {name}")
    profile = os.getenv("USERPROFILE", "")
    # A username may also be a word in a public domain list; flag it as a path component.
    user = os.getenv("USERNAME", "")
    account_dir = "\\" + user + "\\" if user else ""
    for local in (profile, str(ROOT), os.getenv("COMPUTERNAME"), account_dir):
        if not local or len(local) < 6:
            continue
        for value in {local, local.lower(), local.replace("\\", "/"), local.lower().replace("\\", "/")}:
            if any(value.encode(enc) in data for enc in ("utf-8", "utf-16le")):
                raise ValueError(f"machine identifier: {name}")


def tracked():
    raw = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT)
    names = [p.decode("utf-8") for p in raw.split(b"\0") if p]
    if "LICENSE" not in names or "build.ps1" not in names:
        raise ValueError("missing tracked sources; run from a Git checkout")
    for name in names:
        path = ROOT / name
        if path.is_symlink() or not path.resolve().is_relative_to(ROOT) or not path.is_file():
            raise ValueError(f"unsafe source path: {name}")
        inspect_file(name, path.read_bytes())
    print(f"PASS: {len(names)} tracked source files")
    return names


if __name__ == "__main__":
    tracked()
