#!/usr/bin/env python3
"""Checks the installation catalog of a migrated panel."""
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path


MENU = Path(__file__).resolve().parents[1] / "amneziageo-server"


class ComponentCatalogTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="component-catalog-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.data = self.root / "var/lib/amneziageo-server"
        self.data.mkdir(parents=True)
        self.units = self.root / "etc/systemd/system"
        self.units.mkdir(parents=True)
        self.metadata = self.data / "local-components"
        self.health = self.data / "health"
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.command = self.root / "amneziageo-server"
        source = MENU.read_text()
        for prefix in ("/opt/", "/etc/", "/var/lib/", "/usr/local/", "/run/"):
            source = source.replace(prefix, str(self.root) + prefix)
        self.command.write_text(source)
        self.env = dict(os.environ, PATH=f"{self.bin}:{os.environ['PATH']}", AMNEZIAGEO_KIND="package",
                        PANEL_STATE="active", TEST_ROOT=str(self.root))
        self.stub("id", 'echo 0')
        self.stub("systemctl", '''
case "$1" in
  is-active)
    case "$*" in
      *amneziageo-updates*) exit 3 ;;
    esac
    printf '%s\n' "$PANEL_STATE"
    [ "$PANEL_STATE" = active ] ;;
  is-enabled) exit 1 ;;
  *) printf 'unexpected systemctl command\n' >&2; exit 2 ;;
esac
''')
        self.stub("docker", '''
case "$1:$2" in
  ps:-a) printf '%s/compose\n' "$TEST_ROOT" ;;
  compose:ps) printf 'panel-container\n' ;;
  inspect:-f)
    case "$3" in
      *.State.Status*) printf '%s\n' "$PANEL_STATE" ;;
      *.Mounts*) printf '%s/custom-data\n' "$TEST_ROOT" ;;
      *) exit 2 ;;
    esac ;;
  *) exit 2 ;;
esac
''')

    def stub(self, name, body):
        path = self.bin / name
        path.write_text("#!/usr/bin/env sh\n" + body + "\n")
        path.chmod(0o755)

    def invoke(self, *args):
        return subprocess.run(["bash", str(self.command), *args], env=self.env, text=True, capture_output=True, check=False)

    def catalog(self):
        process = self.invoke("components", "status", "--json")
        self.assertEqual(0, process.returncode, process.stderr)
        return json.loads(process.stdout)

    def mark_local(self, path=None):
        target = self.metadata if path is None else path
        target.write_text("amnezia running\nproxy stopped\nupdates stopped\nsubscriptions running\nconfigs running\n")

    def test_existing_panel_reports_local_roles(self):
        self.mark_local()
        catalog = self.catalog()
        self.assertEqual({"installed": True, "kind": "local", "state": "stopped", "autostart": False}, catalog["updates"])
        self.assertEqual({"installed": True, "kind": "local", "state": "running", "autostart": False}, catalog["subscriptions"])
        self.assertEqual(catalog["subscriptions"], catalog["configs"])

    def test_no_metadata_means_no_local_roles(self):
        self.assertTrue(all(not status["installed"] for status in self.catalog().values()))

    def test_metadata_from_a_previous_boot_is_not_used(self):
        self.mark_local()
        os.utime(self.metadata, (100, 100))
        self.health.touch()
        self.assertTrue(all(not status["installed"] for status in self.catalog().values()))

    def test_stopped_rollback_to_older_package_hides_stale_roles(self):
        self.mark_local()
        self.env["PANEL_STATE"] = "inactive"
        package = self.root / "opt/amneziageo-server"
        release = package / "releases/legacy"
        release.mkdir(parents=True)
        (package / "current").symlink_to("releases/legacy")
        (release / "amneziageo-server").write_text("#!/usr/bin/env bash\n")
        self.assertTrue(all(not status["installed"] for status in self.catalog().values()))

    def test_stopped_panel_retains_roles_without_reporting_them_running(self):
        self.mark_local()
        self.env["PANEL_STATE"] = "inactive"
        package = self.root / "opt/amneziageo-server"
        release = package / "releases/current"
        release.mkdir(parents=True)
        (package / "current").symlink_to("releases/current")
        (release / "amneziageo-server").write_bytes(self.command.read_bytes())
        self.assertTrue(all(status["kind"] == "local" and status["state"] == "stopped" for status in self.catalog().values()))

    def test_standalone_updates_take_precedence(self):
        self.mark_local()
        updates = self.root / "opt/amneziageo-updates"
        updates.mkdir(parents=True)
        (updates / "current").symlink_to("releases/legacy")
        (self.units / "amneziageo-updates.service").touch()
        catalog = self.catalog()
        self.assertEqual("package", catalog["updates"]["kind"])
        self.assertEqual("stopped", catalog["updates"]["state"])
        self.assertEqual("local", catalog["subscriptions"]["kind"])

    def test_docker_host_reads_the_actual_panel_data_mount(self):
        self.env.update(AMNEZIAGEO_KIND="docker", PANEL_STATE="running")
        compose = self.root / "compose"
        compose.mkdir()
        (compose / "compose.yaml").touch()
        mounted = self.root / "custom-data"
        mounted.mkdir()
        self.mark_local(mounted / "local-components")
        self.assertEqual("running", self.catalog()["configs"]["state"])
        self.env["PANEL_STATE"] = "exited"
        self.assertEqual("stopped", self.catalog()["configs"]["state"])

    def test_standalone_control_command_points_local_roles_to_the_panel(self):
        self.mark_local()
        for role in ("updates", "subscriptions", "configs"):
            process = self.invoke("components", "stop", role)
            self.assertEqual(1, process.returncode)
            self.assertIn(f"manage the {role} component in the panel settings", process.stderr)


if __name__ == "__main__":
    unittest.main()
