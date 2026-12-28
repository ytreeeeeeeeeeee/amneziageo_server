import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / ".github/scripts"))
from release_policy import Refusal, private_test_plan


def require_build(directory, plan):
    build = json.loads((directory / "build.json").read_text(encoding="utf-8"))
    if (build["release_tag"], build["version"], build["source_commit"], build["channel"]) != (
        plan.release_tag, plan.version, plan.source_commit, plan.channel
    ):
        raise Refusal(f"{directory}: build does not match the test branch head, tag and version")


def stage_asset(source, name, release):
    asset = source / name
    if asset.is_symlink() or not asset.is_file() or asset.stat().st_size == 0:
        raise Refusal(f"{asset}: missing or empty release artifact")
    target = release / name
    shutil.copyfile(asset, target)
    return artifact_metadata(target)


def artifact_metadata(path):
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    return {"name": path.name, "size": path.stat().st_size, "sha256": digest}


def compose_installer(root, release):
    deploy = root / "deploy"
    target = release / "components-docker.sh"
    target.write_bytes((deploy / "components-settings.sh").read_bytes() + b"\n" +
                       (deploy / "components-docker.sh").read_bytes())
    subprocess.run(["bash", "-n", str(target)], check=True)
    return artifact_metadata(target)


def write_release(plan, builds, root, release):
    version = plan.version
    manifest = {
        "version": version,
        "channel": "test",
        "tag": plan.release_tag,
        "published": datetime.now(timezone.utc).isoformat(timespec="seconds").replace("+00:00", "Z"),
        "commit": plan.source_commit,
        "image": "",
        "packages": [],
        "dockerPackages": [],
        "installer": stage_asset(root / "deploy", "amneziageo-server", release),
        "componentsInstaller": compose_installer(root, release),
    }
    components = ("updates", "subscriptions", "configs")
    for component in components:
        manifest[component] = {"image": "", "packages": [], "dockerPackages": []}
    for arch, source in builds.items():
        base = f"amneziageo-server-{version}-linux-{arch}"
        package = stage_asset(source, f"{base}.tar.gz", release)
        package.update(arch=arch, files=stage_asset(source, f"{base}.files", release),
                       pack=stage_asset(source, f"{base}.pack", release))
        manifest["packages"].append(package)
        archive = stage_asset(source, f"{base}.docker.tar.gz", release)
        manifest["dockerPackages"].append(dict(archive, arch=arch))
        for component in components:
            component_base = f"amneziageo-{component}-{version}-linux-{arch}"
            artifact = stage_asset(source, f"{component_base}.tar.gz", release)
            manifest[component]["packages"].append(dict(artifact, arch=arch))
            archive = stage_asset(source, f"{component_base}.docker.tar.gz", release)
            manifest[component]["dockerPackages"].append(dict(archive, arch=arch))
    return manifest


def main():
    parser = argparse.ArgumentParser(description="Stage a complete AmneziaGeo test server release for srvapp")
    parser.add_argument("tag")
    parser.add_argument("x64", type=Path)
    parser.add_argument("arm64", nargs="?", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--x64-only", action="store_true", help="stage only x64 server assets")
    args = parser.parse_args()
    if args.x64_only and args.arm64 is not None:
        parser.error("--x64-only takes only the x64 build directory")
    if not args.x64_only and args.arm64 is None:
        parser.error("an arm64 build directory or --x64-only is required")
    try:
        root = Path(__file__).resolve().parents[1]
        plan = private_test_plan(root, args.tag)
        builds = {"x64": args.x64}
        if args.arm64 is not None:
            builds["arm64"] = args.arm64
        if args.output.exists() or args.output.is_symlink():
            raise Refusal("Output directory already exists")
        for build in builds.values():
            require_build(build, plan)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="ag-server-test-", dir=args.output.parent) as temporary:
            release = Path(temporary) / "release"
            release.mkdir(mode=0o700)
            manifest = write_release(plan, builds, root, release)
            (release / "update.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
            release.rename(args.output)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()
