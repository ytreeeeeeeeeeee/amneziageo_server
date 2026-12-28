#!/usr/bin/env python3
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


LIBRARY = Path("/usr/local/lib/amneziageo-test")
TOOLS = LIBRARY / "android-sdk"
CREDENTIALS = Path("/etc/amneziageo-test/android")
MAX_APK_SIZE = 512 * 1024 * 1024
sys.path.insert(0, str(LIBRARY))
import android_release


def main():
    if len(sys.argv) != 2:
        raise ValueError("An Android test asset name is required")
    name = sys.argv[1]
    match = re.fullmatch(r"AmneziaGeo-([0-9]+\.[0-9]+\.[0-9]+\.[1-9][0-9]*)-android-(arm64|arm)\.apk", name)
    if not match:
        raise ValueError("Invalid Android test asset name")
    version, arch = match.groups()
    android_release.version_code(version)
    credentials = json.loads((CREDENTIALS / "credentials.json").read_bytes())
    environment = os.environ | {
        "AMNEZIAGEO_APK_STORE_PASS": credentials["store_pass"],
        "AMNEZIAGEO_APK_KEY_PASS": credentials["key_pass"],
    }

    with tempfile.TemporaryDirectory(prefix="amneziageo-apk-") as folder:
        root = Path(folder)
        incoming = root / "incoming.apk"
        with incoming.open("wb") as stream:
            total = 0
            for block in iter(lambda: sys.stdin.buffer.read(1024 * 1024), b""):
                total += len(block)
                if total > MAX_APK_SIZE:
                    raise ValueError("The APK exceeds the test signer limit")
                stream.write(block)
        android_release.inspect_apk(incoming, arch)
        identity = subprocess.run([str(TOOLS / "aapt2"), "dump", "badging", str(incoming)],
                                  capture_output=True, check=True, text=True)
        android_release.inspect_manifest(identity.stdout, version)
        aligned = root / "aligned.apk"
        signed = root / name
        subprocess.run([str(TOOLS / "zipalign"), "-P", "16", "4", str(incoming), str(aligned)], check=True, stdout=sys.stderr)
        subprocess.run([str(TOOLS / "apksigner"), "sign", "--ks", str(CREDENTIALS / "release.keystore"),
                        "--ks-key-alias", credentials["alias"], "--ks-pass", "env:AMNEZIAGEO_APK_STORE_PASS",
                        "--key-pass", "env:AMNEZIAGEO_APK_KEY_PASS", "--v4-signing-enabled", "false",
                        "--out", str(signed), str(aligned)], env=environment, check=True, stdout=sys.stderr)
        subprocess.run([str(TOOLS / "zipalign"), "-c", "-P", "16", "4", str(signed)], check=True, stdout=sys.stderr)
        android_release.verify(signed, arch, version, TOOLS)
        with signed.open("rb") as stream:
            shutil.copyfileobj(stream, sys.stdout.buffer)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        raise SystemExit(str(error)) from error
