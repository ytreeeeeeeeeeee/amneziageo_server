#!/usr/bin/env python3
"""Exercise PPA selection and the opt-in APT hook without modifying host packages."""
import os
import subprocess
import tempfile
import unittest
from pathlib import Path


MENU = Path(__file__).resolve().parents[1] / "amneziageo-server"
URL = "https://ppa.launchpadcontent.net/amnezia/ppa/ubuntu/"
KEY = "75C9DD72C799870E310542E24166F2C257290828"


class ModuleSourceTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="module-ppa-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.bin = self.root / "usr/local/bin"
        self.bin.mkdir(parents=True)
        self.config = self.root / "etc"
        self.parts = self.config / "apt/sources.list.d"
        self.parts.mkdir(parents=True)
        self.source = self.parts / "amnezia-ppa.sources"
        self.key = self.config / "apt/keyrings/amnezia-ppa.asc"
        self.hook = self.config / "systemd/system/apt-daily-upgrade.service.d/amneziageo.conf"
        self.release = self.config / "os-release"
        self.release.write_text("ID=ubuntu\nVERSION_CODENAME=resolute\n")
        self.log = self.root / "log"
        self.probe = self.root / "probe"
        self.env = dict(os.environ, PATH=f"{self.bin}:{os.environ['PATH']}", LOG=str(self.log),
                        PROBE=str(self.probe), URL=URL, INSTALLED="ii  1", CANDIDATE="2", ADMIN="")
        script = MENU.read_text().split('\nmain "$@"')[0]
        self.cli = self.bin / "amneziageo-server"
        script = script.replace("/etc/", f"{self.root}/etc/").replace("/usr/local/", f"{self.root}/usr/local/")
        self.cli.write_text(script + """
if [ "$1" = prepare ]; then
    given[kind]=docker
    module_loaded() { [ "$NATIVE" = yes ]; }
    modprobe() { [ -f "$PROBE" ]; }
    forwarding_kept() { return 0; }
    bbr_on() { return 0; }
    headers_metas() { echo linux-headers-generic; }
    swapon() { echo active; }
    prepare_host
else
    module_updates "$1"
fi
""")
        (self.config / "modules-load.d").mkdir()
        self.cli.chmod(0o755)
        self.stub("curl", 'while [ "$1" != -o ]; do shift; done; echo key >"$2"')
        self.stub("systemctl", '[ "$1" = daemon-reload ]')
        self.stub("dpkg-query", 'echo "$INSTALLED"')
        self.stub("dpkg", '''
case "$1" in
    --audit) echo "$AUDIT" ;;
    --compare-versions) [ "$2" -gt "$4" ] ;;
    *) exit 1 ;;
esac''')
        self.stub("apt-get", '''
for arg in "$@"; do
    case "$arg" in
        Dir::Etc::sourcelist=*) cp "${arg#*=}" "$PROBE" ;;
        indextargets) echo "$ADMIN"; exit 0 ;;
        update) exit "${INDEX_ERROR:-0}" ;;
        -s) echo "Inst amneziawg-dkms"; echo "$EXTRA"; exit 0 ;;
        install) exit "${INSTALL_ERROR:-0}" ;;
    esac
done
exit 2''')
        self.stub("apt-cache", '''
case "$*" in
    *"policy amneziawg-dkms") echo "  Candidate: $CANDIDATE" ;;
    *"madison amneziawg-dkms") echo "amneziawg-dkms | ${AVAILABLE-$CANDIDATE} | $URL main amd64 Packages" ;;
    *) exit 2 ;;
esac''')

    def stub(self, name, body):
        path = self.bin / name
        path.write_text(f'#!/bin/sh\necho "{name} $*" >>"$LOG"\n{body}\n')
        path.chmod(0o755)

    def invoke(self, mode, expected=0, **kwargs):
        self.log.write_text("")
        result = subprocess.run(["bash", str(self.cli), mode], text=True, capture_output=True,
                                env={**self.env, **kwargs}, check=False)
        self.assertEqual(expected, result.returncode, result.stderr)
        return self.log.read_text()

    def legacy(self, suite):
        self.key.parent.mkdir(exist_ok=True)
        self.key.write_text("key\n")
        self.source.write_text(f"Types: deb\nURIs: {URL}\nSuites: {suite}\nComponents: main\nSigned-By: {self.key}\n")

    def test_native_module_skips_ppa_and_missing_module_uses_it(self):
        for release in ("jammy", "noble", "resolute"):
            with self.subTest(release):
                self.release.write_text(f"ID=ubuntu\nVERSION_CODENAME={release}\n")
                self.probe.unlink(missing_ok=True)
                self.source.unlink(missing_ok=True)
                self.assertNotIn("amneziawg-dkms", self.invoke("prepare", NATIVE="yes"))
                self.assertFalse(self.source.exists())
                self.assertIn(" install amneziawg-dkms", self.invoke("prepare", NATIVE="no"))
                self.assertIn(f"Suites: {release}\n", self.source.read_text())
                self.assertNotIn(" install amneziawg-dkms", self.invoke("prepare", NATIVE="no"))

    def test_release_and_repeat_install(self):
        for os_id, release, suite in (("ubuntu", "jammy", "jammy"), ("ubuntu", "noble", "noble"),
                                      ("ubuntu", "resolute", "resolute"), ("debian", "bookworm", "noble"),
                                      ("debian", "trixie", "noble")):
            with self.subTest(release):
                self.source.unlink(missing_ok=True)
                self.release.write_text(f"ID={os_id}\nVERSION_CODENAME={release}\n")
                log = self.invoke("source")
                self.assertIn("APT::Update::Error-Mode=any", log)
                self.assertIn("APT::Get::List-Cleanup=false", log)
                self.assertIn(f"Suites: {suite}\n", self.source.read_text())
                self.assertIn(KEY, self.probe.read_text())
                inode = self.source.stat().st_ino
                self.assertNotIn("curl ", self.invoke("source"))
                self.assertEqual(inode, self.source.stat().st_ino)
                self.assertEqual([self.source], list(self.parts.iterdir()))

    def test_legacy_and_matching_admin_entry(self):
        self.legacy("jammy")
        admin = self.parts / "admin.list"
        line = f"deb [signed-by=/custom.asc] {URL} resolute main\n"
        admin.write_text(f"deb [signed-by=/unrelated.asc] https://example.com noble main\n{line}")
        copy = admin.read_bytes()
        self.invoke("run", ADMIN=f"{URL}dists/resolute/main/binary-amd64/Packages {admin}:2")
        self.assertFalse(self.source.exists())
        self.assertIn(f"Signed-By: /custom.asc {KEY}", self.probe.read_text())
        self.assertEqual(copy, admin.read_bytes())

    def test_custom_source_and_disabled_entry_are_preserved(self):
        self.legacy("jammy")
        self.source.write_text(self.source.read_text() + "Enabled: no\n")
        copy = self.source.read_bytes()
        self.invoke("source", 21)
        self.assertEqual(copy, self.source.read_bytes())

    def test_unsupported_offline_and_missing_packages_leave_old_source(self):
        self.legacy("noble")
        copy = self.source.read_bytes()
        self.invoke("source", 21, INDEX_ERROR="100")
        self.invoke("source", 21, AVAILABLE="")
        self.invoke("source", 23, AVAILABLE="3")
        self.release.write_text("ID=unknown\nVERSION_CODENAME=unknown\n")
        self.invoke("source", 20)
        self.assertEqual(copy, self.source.read_bytes())

    def test_explicit_opt_in_and_removal(self):
        self.assertNotIn("systemctl", self.invoke("source"))
        self.assertFalse(self.hook.exists())
        self.assertIn("systemctl daemon-reload", self.invoke("enable"))
        self.assertIn(f"ExecStartPre=-{self.cli} module-updates run", self.hook.read_text())
        self.invoke("disable")
        self.assertFalse(self.hook.exists())
        self.hook.write_text("# administrator\n")
        self.invoke("disable", 1)
        self.invoke("enable", 1)
        self.assertEqual("# administrator\n", self.hook.read_text())

    def test_upgrade_uses_only_module_and_skips_current(self):
        self.legacy("jammy")
        self.assertIn("--no-remove --no-install-recommends --only-upgrade install amneziawg-dkms", self.invoke("run"))
        self.assertIn("Suites: resolute\n", self.source.read_text())
        self.assertNotIn(" install ", self.invoke("run", INSTALLED="ii  2"))
        self.assertNotIn(" install ", self.invoke("run", 22, AUDIT="pending"))
        self.assertIn("--only-upgrade", self.invoke("repair", INSTALLED="iF  1", AUDIT="pending"))
        self.invoke("repair", 22, INSTALL_ERROR="100")

    def test_held_or_absent_package_downgrade_and_extra_changes(self):
        self.invoke("run", 21)
        self.assertFalse(self.source.exists())
        self.legacy("noble")
        self.invoke("run", 20, INSTALLED="rc  1")
        self.invoke("run", 23, INSTALLED="hi  1")
        self.invoke("run", 23, INSTALLED="ii  3")
        self.invoke("run", 23, EXTRA="Inst unrelated")


if __name__ == "__main__":
    unittest.main()
