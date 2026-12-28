"""Exercise full and selective installation using the host menu."""
import itertools
import json
import subprocess
import tempfile
import unittest
from pathlib import Path


DEPLOY = Path(__file__).resolve().parents[1]
SCRIPT = (DEPLOY / "amneziageo-server").read_text().rsplit('main "$@"', 1)[0]
ROLES = ["amnezia", "updates", "subscriptions", "proxy"]


class SelectionTests(unittest.TestCase):
    def run_menu(self, script, *args):
        return subprocess.run(["bash", "-s", "--", *args], input=SCRIPT + "\n" + script,
                              capture_output=True, text=True, check=True).stdout

    def test_all_combinations(self):
        for kind in ("package", "docker"):
            for count in range(1, 5):
                for roles in itertools.combinations(ROLES, count):
                    with self.subTest(kind=kind, roles=roles), tempfile.TemporaryDirectory() as data:
                        output = self.run_menu(r"""
data=$1
given[kind]=$2
given[components]=$3
given[role]=$4
given[license]=yes
given[go]=yes
role() { printf none; }
kind() { printf none; }
component_kind() { printf none; }
need_docker() { :; }
release_arch() { printf x64; }
install_panel() { panel_components; }
components_apply() { shift 2; printf 'selected=%s\n' "$*"; }
install_host_run
""", data, kind, ",".join(reversed(roles)), "full" if count == 4 else "components")
                        manifest = Path(data, "installed-roles.json")
                        if "amnezia" in roles:
                            self.assertEqual({name.title(): name in roles for name in ROLES},
                                             json.loads(manifest.read_text()))
                        else:
                            self.assertFalse(manifest.exists())
                            self.assertIn("selected=" + " ".join(roles) + "\n", output)

    def test_existing_database_keeps_roles(self):
        with tempfile.TemporaryDirectory() as data:
            Path(data, "server.db").touch()
            file = Path(data, "installed-roles.json")
            file.write_text("before")
            self.run_menu("data=$1; given[components]=all; panel_components", data)
            self.assertEqual("before", file.read_text())

    def test_custom_database_keeps_existing_selection(self):
        with tempfile.TemporaryDirectory() as data:
            file = Path(data, "installed-roles.json")
            file.write_text("before")
            self.run_menu("data=$1; given[components]=all; panel_components", data)
            self.assertEqual("before", file.read_text())

    def test_legacy_update_reuses_the_installed_service(self):
        for kind in ("package", "docker"):
            script = r"""
given[kind]=$1
given[components]=$2
given[role]=components
given[license]=yes
given[go]=yes
role() { printf components; }
kind() { printf none; }
component_kind() { if [ "$1" = configs ]; then printf '%s' "${given[kind]}"; else printf none; fi; }
need_docker() { :; }
release_arch() { printf x64; }
components_apply() { shift 2; printf 'selected=%s\n' "$*"; }
install_host_run
"""
            self.assertIn("selected=configs", self.run_menu(script, kind, "configs"))
            self.assertNotIn("selected=", self.run_menu(script, kind, "subscriptions"))

    def test_proxy_uses_verified_server_artifact(self):
        with tempfile.TemporaryDirectory() as data:
            digest = "a" * 64
            file = Path(data, "update.json")
            manifest = dict(image="ghcr.io/bor-project/amneziageo-server@sha256:" + digest,
                            componentsInstaller=dict(name="components-docker.sh", sha256=digest))
            for key, suffix in (("packages", ""), ("dockerPackages", ".docker")):
                manifest[key] = [dict(arch="x64", sha256=digest,
                                      name=f"amneziageo-server-1.0.0.1-linux-x64{suffix}.tar.gz")]
            file.write_text(json.dumps(manifest))
            command = 'component_artifacts "$1" "$2" 1.0.0.1 x64 proxy'
            for mode in ("package", "test-docker", "docker"):
                output = self.run_menu(command, str(file), mode)
                self.assertIn("proxy ", output)
                self.assertIn("amneziageo-server", output)
                self.assertIn(digest, output)
            manifest["image"] = "ghcr.io/other/server:latest"
            file.write_text(json.dumps(manifest))
            with self.assertRaises(subprocess.CalledProcessError):
                self.run_menu(command, str(file), "docker")

    def test_proxy_reinstall_preserves_credentials_and_settings(self):
        with tempfile.TemporaryDirectory() as data:
            command = '. "$1"; component_prepare_config proxy "$2"'
            args = [str(DEPLOY / "components-settings.sh"), data]
            self.run_menu(command, *args)
            config = Path(data, "proxies.json")
            self.assertEqual([], json.loads(config.read_text())["proxies"])
            config.write_text("existing")
            self.run_menu(command, *args)
            self.assertEqual("existing", config.read_text())
