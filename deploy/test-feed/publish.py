#!/usr/bin/env python3
import argparse
import fcntl
import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import tempfile
from pathlib import Path


TAG = re.compile(r"v((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.[1-9][0-9]*)-test\.([1-9][0-9]*)")
SHA256 = re.compile(r"[0-9a-f]{64}")
COMMIT = re.compile(r"[0-9a-f]{40}")
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,199}")
PRODUCTS = ("client", "server")
MAX_MANIFEST_SIZE = 1024 * 1024


def require(condition, message):
    if not condition:
        raise ValueError(message)


def parse_tag(tag):
    result = TAG.fullmatch(tag) if isinstance(tag, str) else None
    require(result is not None, f"Invalid test tag: {tag!r}")
    version, sequence = result.groups()
    return version, tuple(map(int, (*version.split("."), sequence)))


def package_table(manifest, key, dimensions, expected):
    records = manifest.get(key)
    require(isinstance(records, list) and all(isinstance(item, dict) for item in records),
            f"Missing or invalid package list: {key}")
    matrix = [tuple(item.get(field) for field in dimensions) for item in records]
    require(len(matrix) == len(expected) and all(isinstance(value, str) for row in matrix for value in row)
            and set(matrix) == set(expected), f"Invalid package matrix: {key}")
    for row, item in zip(matrix, records):
        require(item.get("name") == expected[row], f"Unexpected asset in {key}: {item.get('name')!r}")
    return records


def artifacts(product, tag, manifest):
    version, _ = parse_tag(tag)
    require(isinstance(manifest, dict) and manifest.get("tag") == tag and manifest.get("version") == version
            and manifest.get("channel") == "test", "Manifest release identity does not match the test tag")
    commit = manifest.get("commit")
    require(isinstance(commit, str) and COMMIT.fullmatch(commit), "Manifest must contain a source commit")

    if product == "client":
        expected = {}
        for arch in ("x64", "arm64"):
            expected["windows", arch, "fdd"] = f"AmneziaGeo-{version}-win-{arch}-fdd.exe"
            expected["windows", arch, "scd"] = f"AmneziaGeo-{version}-win-{arch}.exe"
        for arch in ("amd64", "arm64"):
            for variant in ("amneziageo", "amneziageo-gui"):
                expected["linux", arch, variant] = f"{variant}_{version}_{arch}.deb"
        for arch in ("arm64", "arm"):
            expected["android", arch, "apk"] = f"AmneziaGeo-{version}-android-{arch}.apk"
        records = package_table(manifest, "installers", ("platform", "arch", "variant"), expected)
        require(manifest.get("setup") in (None, expected["windows", "x64", "fdd"]), "Invalid legacy setup asset")
    else:
        require(not manifest.get("image"), "Test server must ship Docker archives")
        packages = manifest.get("packages")
        require(isinstance(packages, list) and all(isinstance(item, dict) for item in packages), "Missing server packages")
        arches = [item.get("arch") for item in packages]
        require(arches and all(arch in ("x64", "arm64") for arch in arches) and len(set(arches)) == len(arches),
                "Invalid server architectures")
        expected = {(arch,): f"amneziageo-server-{version}-linux-{arch}.tar.gz" for arch in arches}
        native = package_table(manifest, "packages", ("arch",), expected)
        records = list(native)
        for item in native:
            stem = item["name"].removesuffix(".tar.gz")
            for key in ("pack", "files"):
                additional = item.get(key)
                require(isinstance(additional, dict) and additional.get("name") == f"{stem}.{key}",
                        f"Missing asset: {stem}.{key}")
                records.append(additional)
        expected = {(arch,): f"amneziageo-server-{version}-linux-{arch}.docker.tar.gz" for arch in arches}
        records.extend(package_table(manifest, "dockerPackages", ("arch",), expected))
        for component in ("updates", "subscriptions", "configs"):
            entry = manifest.get(component)
            require(isinstance(entry, dict) and not entry.get("image"), f"Invalid component: {component}")
            expected = {(arch,): f"amneziageo-{component}-{version}-linux-{arch}.tar.gz" for arch in arches}
            records.extend(package_table(entry, "packages", ("arch",), expected))
            expected = {(arch,): f"amneziageo-{component}-{version}-linux-{arch}.docker.tar.gz" for arch in arches}
            records.extend(package_table(entry, "dockerPackages", ("arch",), expected))
        component_installer = manifest.get("componentsInstaller")
        require(isinstance(component_installer, dict) and component_installer.get("name") == "components-docker.sh",
                "Missing standalone component installer")
        records.append(component_installer)
        installer = manifest.get("installer")
        if installer is not None:
            require(isinstance(installer, dict) and installer.get("name") == "amneziageo-server",
                    "Invalid server installer asset")
            records.append(installer)

    files = {}
    for record in records:
        name, size, digest = record.get("name"), record.get("size"), record.get("sha256")
        require(isinstance(name, str) and NAME.fullmatch(name) and name not in files,
                f"Invalid or duplicate asset name: {name!r}")
        require(type(size) is int and size > 0 and isinstance(digest, str) and SHA256.fullmatch(digest),
                f"Invalid size or SHA-256: {name}")
        files[name] = (size, digest)
    return files


def open_staged(directory_fd, name, owner):
    source_fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory_fd)
    source = os.fdopen(source_fd, "rb")
    info = os.fstat(source_fd)
    if not stat.S_ISREG(info.st_mode) or info.st_uid != owner or info.st_nlink != 1:
        source.close()
        raise ValueError(f"Asset must be a regular file owned by the publisher: {name}")
    return source


def copy_asset(directory_fd, name, owner, destination, expected):
    total = 0
    digest = hashlib.sha256()
    size, sha256 = expected
    with open_staged(directory_fd, name, owner) as source, destination.open("xb") as target:
        require(os.fstat(source.fileno()).st_size == size, f"Unexpected asset size: {name}")
        for block in iter(lambda: source.read(1024 * 1024), b""):
            total += len(block)
            require(total <= size, f"Asset changed during publication: {name}")
            digest.update(block)
            target.write(block)
        require(total == size and digest.hexdigest() == sha256, f"Asset integrity check failed: {name}")
        target.flush()
        os.fsync(target.fileno())


def sync_directory(directory):
    fd = os.open(directory, os.O_DIRECTORY | os.O_RDONLY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def replace_bytes(path, content):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix=f".{path.name}.", delete=False) as stream:
        pending = Path(stream.name)
        try:
            stream.write(content)
            stream.flush()
            os.fsync(stream.fileno())
            pending.chmod(0o644)
            pending.replace(path)
            sync_directory(path.parent)
        finally:
            pending.unlink(missing_ok=True)


class ReleaseStore:
    def __init__(self, storage, state, signing_key, max_versions, uploader, sudo_sign=False):
        self.storage = storage
        self.state = state
        self.signing_key = signing_key
        self.max_versions = max_versions
        self.uploader = uploader
        self.sudo_sign = sudo_sign

    def product_dir(self, product):
        return self.storage / "public" / product

    def initialize(self):
        self.state.mkdir(mode=0o700, parents=True, exist_ok=True)
        self.storage.mkdir(mode=0o750, parents=True, exist_ok=True)
        (self.storage / ".staging").mkdir(mode=0o700, exist_ok=True)
        for product in PRODUCTS:
            directory = self.product_dir(product)
            directory.mkdir(mode=0o755, parents=True, exist_ok=True)
            if not (directory / "index.json").exists():
                self.write_index(product, [])

    def index(self, product):
        data = json.loads((self.product_dir(product) / "index.json").read_bytes())
        releases = data["releases"]
        require(isinstance(releases, list), "Invalid release index")
        for tag in releases:
            parse_tag(tag)
        require(len(set(releases)) == len(releases), "Duplicate release index entry")
        return releases

    def write_index(self, product, releases):
        content = json.dumps({"releases": releases}, indent=2) + "\n"
        replace_bytes(self.product_dir(product) / "index.json", content.encode("utf-8"))

    def high_water(self, product):
        path = self.state / f"{product}.last-tag"
        return parse_tag(path.read_text().strip())[1][:-1] if path.exists() else ()

    def prune(self, product, releases):
        directory = self.product_dir(product)
        for entry in directory.iterdir():
            if TAG.fullmatch(entry.name) and entry.is_dir() and entry.name not in releases:
                require(not entry.is_symlink() and entry.resolve().parent == directory.resolve(),
                        f"Unexpected release directory: {entry}")
                shutil.rmtree(entry)
        sync_directory(directory)

    def set_current(self, product, selected, previous):
        others = sorted(set(previous) - {selected}, key=lambda tag: parse_tag(tag)[1], reverse=True)
        releases = [selected, *others][:self.max_versions]
        self.write_index(product, releases)
        self.prune(product, releases)
        return releases

    def publish(self, product, tag, staging):
        _, parts = parse_tag(tag)
        directory = self.product_dir(product)
        previous = self.index(product)
        destination = directory / tag
        high_water = max([self.high_water(product), *(parse_tag(item)[1][:-1] for item in previous)])
        staging_fd = os.open(staging, os.O_DIRECTORY | os.O_RDONLY | os.O_NOFOLLOW)
        try:
            info = os.fstat(staging_fd)
            require(info.st_uid == self.uploader and not info.st_mode & 0o077,
                    "Staging directory must be owned by the publisher with mode 0700")
            with open_staged(staging_fd, "update.json", self.uploader) as source:
                content = source.read(MAX_MANIFEST_SIZE + 1)
            require(len(content) <= MAX_MANIFEST_SIZE, "The update manifest is too large")
            files = artifacts(product, tag, json.loads(content))
            require(set(os.listdir(staging_fd)) == {"update.json", *files}, "Staging contains missing or unexpected assets")
            if destination.exists():
                require(not destination.is_symlink() and (destination / "update.json").read_bytes() == content,
                        "A different release already uses this tag")
                if tag in previous:
                    return previous
            else:
                require(parts[:-1] > high_water, "The numeric version must increase and cannot be reused")
                with tempfile.TemporaryDirectory(dir=self.storage / ".staging") as work:
                    pending = Path(work) / tag
                    pending.mkdir(mode=0o755)
                    for name, metadata in files.items():
                        copy_asset(staging_fd, name, self.uploader, pending / name, metadata)
                    replace_bytes(pending / "update.json", content)
                    signature = pending / "update.json.sig"
                    sign = ["/usr/bin/openssl", "dgst", "-sha256", "-sign", str(self.signing_key)]
                    if self.sudo_sign:
                        sign = ["/usr/bin/sudo", "-n", *sign]
                    with signature.open("xb") as stream:
                        subprocess.run(sign, input=content, stdout=stream, check=True)
                        os.fsync(stream.fileno())
                    signature.chmod(0o644)
                    sync_directory(pending)
                    pending.rename(destination)
                    sync_directory(directory)
            require(parts[:-1] >= high_water, "The numeric version was already superseded")
            replace_bytes(self.state / f"{product}.last-tag", f"{tag}\n".encode("ascii"))
            return self.set_current(product, tag, previous)
        finally:
            os.close(staging_fd)

    def select(self, product, tag):
        previous = self.index(product)
        require(tag in previous and (self.product_dir(product) / tag / "update.json.sig").is_file(),
                "Release is not retained")
        return self.set_current(product, tag, previous)


def main():
    parser = argparse.ArgumentParser(description="Publish AmneziaGeo test builds to srvapp")
    commands = parser.add_subparsers(dest="action", required=True)
    publish = commands.add_parser("publish")
    publish.add_argument("product", choices=PRODUCTS)
    publish.add_argument("tag")
    publish.add_argument("staging", type=Path)
    select = commands.add_parser("select")
    select.add_argument("product", choices=PRODUCTS)
    select.add_argument("tag")
    for action in ("list", "prune"):
        commands.add_parser(action).add_argument("product", choices=PRODUCTS)
    commands.add_parser("init")
    args = parser.parse_args()

    config = json.loads(Path("/etc/amneziageo-test/publisher.json").read_bytes())
    mountpoint = Path(config["mountpoint"])
    require(mountpoint.is_absolute() and mountpoint.is_mount(), f"External disk is not mounted: {mountpoint}")
    require(mountpoint.stat().st_dev != mountpoint.parent.stat().st_dev, f"Not a separate filesystem: {mountpoint}")
    max_versions = config.get("max_versions", 3)
    require(type(max_versions) is int and max_versions > 0, "max_versions must be a positive integer")
    store = ReleaseStore(mountpoint / "amneziageo-test", Path("/var/lib/amneziageo-test"),
                         Path("/etc/amneziageo-test/manifest.key"), max_versions, os.getuid(), sudo_sign=True)
    store.state.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (store.state / "publish.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        store.initialize()
        if args.action == "init":
            return
        if args.action == "publish":
            releases = store.publish(args.product, args.tag, args.staging)
        elif args.action == "select":
            releases = store.select(args.product, args.tag)
        else:
            releases = store.index(args.product)
            if args.action == "prune" and releases:
                releases = store.set_current(args.product, releases[0], releases)
        print(json.dumps({"releases": releases}))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        raise SystemExit(str(error)) from error
