import hashlib
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path

from publish import ReleaseStore


class PublishTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.key = self.root / "manifest.pem"
        subprocess.run(["openssl", "genpkey", "-quiet", "-algorithm", "RSA", "-out", str(self.key)], check=True)
        storage = tempfile.TemporaryDirectory(dir=os.environ.get("AMNEZIAGEO_TEST_STORAGE_PARENT"))
        self.addCleanup(storage.cleanup)
        self.store = ReleaseStore(Path(storage.name), self.root / "state", self.key, 3, os.getuid())
        self.store.initialize()

    def stage(self, version, product="client", sequence=1, archs=("x64", "arm64")):
        directory = Path(tempfile.mkdtemp(dir=self.root))
        tag = f"v{version}-test.{sequence}"
        manifest = {"tag": tag, "version": version, "channel": "test", "commit": "1" * 40}

        def asset(name, **metadata):
            content = name.encode()
            (directory / name).write_bytes(content)
            return {"name": name, "size": len(content), "sha256": hashlib.sha256(content).hexdigest(), **metadata}

        if product == "client":
            installers = []
            for arch in ("x64", "arm64"):
                installers.append(asset(f"AmneziaGeo-{version}-win-{arch}-fdd.exe", platform="windows", arch=arch, variant="fdd"))
                installers.append(asset(f"AmneziaGeo-{version}-win-{arch}.exe", platform="windows", arch=arch, variant="scd"))
            for arch in ("amd64", "arm64"):
                for variant in ("amneziageo", "amneziageo-gui"):
                    installers.append(asset(f"{variant}_{version}_{arch}.deb", platform="linux", arch=arch, variant=variant))
            for arch in ("arm64", "arm"):
                installers.append(asset(f"AmneziaGeo-{version}-android-{arch}.apk", platform="android", arch=arch, variant="apk"))
            manifest["installers"] = installers
            manifest["setup"] = f"AmneziaGeo-{version}-win-x64-fdd.exe"
        else:
            manifest["image"] = ""
            manifest["packages"] = [
                asset(f"{stem}.tar.gz", arch=arch, pack=asset(f"{stem}.pack"), files=asset(f"{stem}.files"))
                for arch in archs for stem in (f"amneziageo-server-{version}-linux-{arch}",)
            ]
            manifest["dockerPackages"] = [asset(f"amneziageo-server-{version}-linux-{arch}.docker.tar.gz", arch=arch) for arch in archs]
            for component in ("updates", "subscriptions", "configs"):
                manifest[component] = {
                    "image": "",
                    "packages": [asset(f"amneziageo-{component}-{version}-linux-{arch}.tar.gz", arch=arch) for arch in archs],
                    "dockerPackages": [asset(f"amneziageo-{component}-{version}-linux-{arch}.docker.tar.gz", arch=arch) for arch in archs],
                }
            manifest["componentsInstaller"] = asset("components-docker.sh")
            manifest["installer"] = asset("amneziageo-server")
        (directory / "update.json").write_text(json.dumps(manifest), encoding="utf-8")
        return tag, directory

    def test_retains_three_and_selects_rollback(self):
        tags = []
        for number in range(1, 5):
            tag, staging = self.stage(f"2.0.1.{number}")
            self.store.publish("client", tag, staging)
            tags.append(tag)
        self.assertEqual(self.store.index("client"), [tags[3], tags[2], tags[1]])
        directory = self.store.product_dir("client")
        self.assertFalse((directory / tags[0]).exists())
        self.assertEqual(self.store.select("client", tags[1]), [tags[1], tags[3], tags[2]])
        self.assertFalse(self.store.index("server"))
        self.store.max_versions = 1
        self.store.select("client", tags[1])
        self.assertEqual(self.store.index("client"), [tags[1]])
        with self.assertRaisesRegex(ValueError, "numeric version"):
            self.store.publish("client", *self.stage("2.0.1.4", sequence=2))

    def test_publisher_signs_exact_manifest_bytes(self):
        tag, staging = self.stage("2.0.1.1", "server")
        self.assertEqual(self.store.publish("server", tag, staging), [tag])
        self.assertEqual(self.store.publish("server", tag, staging), [tag])
        served = self.store.product_dir("server") / tag
        self.assertEqual((served / "update.json").read_bytes(), (staging / "update.json").read_bytes())
        public_key = self.root / "public.pem"
        subprocess.run(["openssl", "pkey", "-in", str(self.key), "-pubout", "-out", str(public_key)], check=True)
        subprocess.run(["openssl", "dgst", "-sha256", "-verify", str(public_key),
                        "-signature", str(served / "update.json.sig"), str(served / "update.json")],
                       check=True, stdout=subprocess.DEVNULL)

    def test_x64_server_can_publish_without_arm64(self):
        tag, staging = self.stage("2.0.1.1", "server", archs=("x64",))
        self.assertEqual(self.store.publish("server", tag, staging), [tag])
        self.assertFalse(any("arm64" in item.name for item in (self.store.product_dir("server") / tag).iterdir()))

    def test_invalid_upload_keeps_current_release(self):
        current, staging = self.stage("2.0.1.1")
        self.store.publish("client", current, staging)
        tag, staging = self.stage("2.0.1.2")
        corrupt = staging / "AmneziaGeo-2.0.1.2-win-x64.exe"
        corrupt.write_bytes(b"!" * corrupt.stat().st_size)
        with self.assertRaisesRegex(ValueError, "integrity check failed"):
            self.store.publish("client", tag, staging)
        self.assertEqual(self.store.index("client"), [current])
        self.assertFalse((self.store.product_dir("client") / tag).exists())

    def test_symlink_cannot_be_published(self):
        tag, staging = self.stage("2.0.1.1")
        asset = staging / "AmneziaGeo-2.0.1.1-win-x64.exe"
        target = self.root / asset.name
        asset.rename(target)
        asset.symlink_to(target)
        with self.assertRaises(OSError):
            self.store.publish("client", tag, staging)
        self.assertFalse(self.store.index("client"))


if __name__ == "__main__":
    unittest.main()
