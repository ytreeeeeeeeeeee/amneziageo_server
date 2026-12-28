"""Exercise the GRUB, DKMS and repair paths without modifying the host."""
import contextlib
import fcntl
import io
import os
import subprocess
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

MENU = Path(__file__).resolve().parents[1] / 'amneziageo-server'
SOURCE = MENU.read_text()
BOOT = SOURCE.split("<<'PY_BOOT'\n", 1)[1].split('\nPY_BOOT\n', 1)[0]
OLD = '7.0.0-43-generic'
NEW = '7.0.0-44-generic'
OLD_ID = f'gnulinux-advanced-disk>gnulinux-{OLD}-advanced-disk'


def config(default='0', initrd=True, base=NEW):
    return f'''if [ "$next_entry" ]; then
  set default="$next_entry"
else
  set default="{default}"
fi
menuentry 'Ubuntu' $menuentry_id_option 'gnulinux-simple-disk' {{
    linux /boot/vmlinuz-{base} root=UUID=a
    {"initrd /boot/initrd.img-" + base if initrd else ""}
}}
submenu 'Advanced options for Ubuntu' $menuentry_id_option 'gnulinux-advanced-disk' {{
  menuentry 'Previous' $menuentry_id_option 'gnulinux-{OLD}-advanced-disk' {{
    linux /vmlinuz-{OLD} root=UUID=a
    initrd /intel-ucode.img /initrd.img-{OLD}
  }}
}}
'''


class BootTests(unittest.TestCase):
    def setUp(self):
        module = types.ModuleType('host_boot')
        with patch.dict(os.environ):
            exec(compile(BOOT, str(MENU), 'exec'), module.__dict__)
        self.boot = module
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        module.BOOT = root
        module.GRUB = root / 'grub.cfg'
        module.MODULES = root / 'modules'
        module.LOCK = root / 'repair.lock'
        module.RUNNING = OLD
        module.container = lambda: False
        module.hyperv = lambda: True
        module.disk_drivers = lambda: {'hv_storvsc', 'hv_vmbus'}
        module.apt_busy = lambda: False
        module.space_ok = lambda _: True
        module.query = self.query
        module.apply = self.apply
        self.calls = []
        self.pending = self.env = ''
        self.inspector = 'init\n/kernel/hv_vmbus.ko.zst\n/kernel/hv_storvsc.ko.xz\n'
        self.failed_dkms = False
        for kernel in [OLD, NEW]:
            with (root / ('vmlinuz-' + kernel)).open('wb') as file:
                file.seek(514)
                file.write(b'HdrS')
                file.truncate(2 << 20)
            (root / ('initrd.img-' + kernel)).write_text('working')
            build = module.MODULES / kernel / 'build'
            build.mkdir(parents=True)
            (build / 'Makefile').touch()
        self.image = root / ('initrd.img-' + NEW)
        self.old = root / ('initrd.img-' + OLD)
        self.grub = module.GRUB
        self.grub.write_text(config())
        for stub in (patch('os.geteuid', return_value=0), patch('shutil.which', side_effect=lambda name: name)):
            stub.start()
            self.addCleanup(stub.stop)

    def query(self, *args, **kwargs):
        if args[0] == 'dpkg':
            return self.pending if args[1] == '--audit' else ''
        if args[0] == 'grub-editenv':
            return self.env
        if args[0] in ('lsinitrd', 'lsinitramfs'):
            return self.inspector
        if args[0] == 'modinfo':
            return None if self.failed_dkms and NEW in args else 'amneziawg.ko'
        if args[0] == 'dpkg-query':
            return 'ii '
        if args[0] == 'dkms':
            if '-k' not in args:
                return 'amneziawg/1.0.0: added'
            return 'added' if self.failed_dkms and NEW in args else f'amneziawg, {args[-1]}, x86_64: installed'
        raise AssertionError(args)

    def apply(self, *args):
        self.calls.append(args)
        if args[0] == 'dpkg':
            self.pending = ''
        if args[0] == 'dkms':
            self.failed_dkms = False
        if args[0] == 'update-initramfs':
            self.image.write_text('fixed')
        if args[0] == 'dracut':
            self.assertEqual(('--force', NEW), (args[1], args[3]))
            staged = Path(args[2])
            self.assertEqual(self.image.name, staged.name)
            self.assertEqual(self.image.parent, staged.parent.parent)
            staged.write_text('fixed')
        if args[0] == 'update-grub':
            self.grub.write_text(config())
        return 0

    def test_missing_initrd_and_dkms(self):
        with patch('shutil.which', side_effect=lambda name: None if name == 'dracut' else name):
            self.check_repair('update-initramfs')

    def test_missing_initrd_and_dkms_with_dracut(self):
        with patch('shutil.which', side_effect=lambda name: None if name == 'update-initramfs' else name):
            self.check_repair('dracut')

    def check_repair(self, builder):
        self.image.unlink()
        self.failed_dkms = True
        self.pending = 'linux-image-' + NEW + ' unpacked'
        report = self.boot.check()
        self.assertEqual('bootRisk', report['state'])
        self.assertEqual(NEW, report['next'])
        self.assertEqual(['missingInitrd', 'missingModule', 'dkmsFailed', 'dpkgPending'], report['reasons'])
        self.assertEqual(['updateModule', 'configurePackages', 'buildModule', 'rebuildInitrd', 'updateGrub'], report['plan'])
        self.assertEqual([], self.calls)
        with contextlib.redirect_stdout(io.StringIO()) as events:
            self.boot.repair([NEW, ','.join(report['plan'])], str(MENU))
        self.assertIn('STEP:recheck', events.getvalue())
        self.assertEqual(('bash', str(MENU), 'module-updates', 'repair'), self.calls[0])
        self.assertEqual('working', self.old.read_text())
        self.assertEqual('ready', self.boot.check()['state'])
        self.assertEqual('fixed', self.image.read_text())
        self.assertEqual(['bash', 'dpkg', 'dkms', builder, 'update-grub'], [a[0] for a in self.calls])
        self.assertEqual([], self.boot.check()['plan'])

    def test_dkms_only(self):
        self.failed_dkms = True
        self.assertEqual('vpnRisk', self.boot.check()['state'])
        self.assertEqual(['updateModule', 'buildModule'], self.boot.check()['plan'])
        (self.boot.MODULES / NEW / 'build/Makefile').unlink()
        self.assertFalse(self.boot.check()['canRepair'])

    def test_pinned_or_one_shot(self):
        self.image.unlink()
        for default in ('1>0', OLD_ID, 'Advanced options for Ubuntu>Previous'):
            self.grub.write_text(config(default))
            self.assertEqual(OLD, self.boot.check()['target'])
        self.grub.write_text(config('$saved_entry'))
        (self.boot.BOOT / 'grubenv').touch()
        self.env = 'saved_entry=1>0\n'
        self.assertEqual('ready', self.boot.check()['state'])
        self.env += 'next_entry=0\n'
        self.assertEqual('bootRisk', self.boot.check()['state'])
        self.env = 'next_entry=absent\n'
        self.assertEqual('unknown', self.boot.check()['state'])

    def test_grub_only(self):
        self.grub.write_text(config(initrd=False))
        self.assertEqual(['updateGrub'], self.boot.check()['plan'])
        self.grub.write_text(config().replace('initrd.img-' + NEW, 'initrd.img-' + OLD))
        self.assertIn('unboundInitrd', self.boot.check()['reasons'])
        self.grub.write_text('menuentry "other" {\n chainloader +1\n}\n')
        self.assertEqual('unknown', self.boot.check()['state'])

    def test_hyperv_drivers(self):
        self.inspector = 'init\n/kernel/hv_storvsc.ko\n'
        self.assertIn('missingDrivers', self.boot.check()['reasons'])
        (self.boot.MODULES / NEW / 'modules.builtin').write_text('kernel/drivers/hv/hv_vmbus.ko\n')
        self.assertEqual('ready', self.boot.check()['state'])
        self.inspector = None
        self.assertIn('corruptInitrd', self.boot.check()['reasons'])

    def test_interrupted_before_update_grub(self):
        self.grub.write_text(config(base=OLD))
        self.pending = f' linux-image-{NEW} pending\n'
        self.image.unlink()
        report = self.boot.check()
        self.assertEqual((OLD, NEW), (report['next'], report['target']))
        self.assertIn('fallback', report['reasons'])

    def test_automatic_guard_and_removal_after_repair(self):
        generated = self.grub.with_name('grub.cfg.new')
        for bad in (True, False):
            generated.write_text(config())
            self.failed_dkms = bad
            with contextlib.redirect_stdout(io.StringIO()) as output, patch('os.fstat', wraps=os.fstat) as stat:
                actual = os.fstat._mock_wraps
                stat.side_effect = lambda fd: generated.stat() if fd == 1 else actual(fd)
                self.boot.emit_guard()
            self.assertEqual(bad, OLD_ID in output.getvalue())
            self.grub.write_text(config() + output.getvalue())
            self.assertEqual(OLD if bad else NEW, self.boot.check()['next'])
            self.assertEqual(NEW, self.boot.check()['target'])

    def test_grub_reboot_overrides_guard(self):
        self.grub.write_text(config() + self.boot.GUARD + OLD_ID + '\n')
        (self.boot.BOOT / 'grubenv').touch()
        self.image.unlink()
        self.assertEqual(OLD, self.boot.check()['next'])
        self.env = 'next_entry=0\n'
        report = self.boot.check()
        self.assertEqual(NEW, report['next'])
        self.assertNotIn('fallback', report['reasons'])

    def test_unrelated_package_failure_requires_manual_check(self):
        self.pending = ' openssh-server configuration pending\n'
        result = self.boot.check()
        self.assertEqual('unknown', result['state'])
        self.assertFalse(result['canRepair'])

    def test_no_bootable_image_or_ambiguous_loader(self):
        (self.boot.BOOT / ('vmlinuz-' + NEW)).write_bytes(b'broken')
        self.assertIn('invalidImage', self.boot.check()['reasons'])
        (self.boot.BOOT / ('vmlinuz-' + NEW)).unlink()
        self.assertIn('missingKernel', self.boot.check()['reasons'])
        self.grub.write_text(config('$dynamic_default'))
        self.assertEqual('unknown', self.boot.check()['state'])
        self.grub.unlink()
        self.assertIn('noGrub', self.boot.check()['reasons'])

    def test_unavailable_or_busy(self):
        with patch('os.geteuid', return_value=1001):
            self.assertIn('noAccess', self.boot.check()['reasons'])
        self.boot.apt_busy = lambda: True
        self.assertEqual('updating', self.boot.check()['state'])
        self.boot.container = lambda: True
        self.assertEqual('unavailable', self.boot.check()['state'])

    def test_failed_or_concurrent_repair(self):
        self.failed_dkms = True
        args = [NEW, 'updateModule,buildModule']
        def denied(code, arguments):
            with self.assertRaises(SystemExit), contextlib.redirect_stdout(io.StringIO()) as error:
                self.boot.repair(arguments, str(MENU))
            self.assertIn('ERROR:' + code, error.getvalue())

        denied('planChanged', [NEW, 'updateGrub'])
        denied('planChanged', [OLD, args[1]])
        with self.boot.LOCK.open('a') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            denied('aptBusy', args)
        self.boot.apply = lambda *args: 21
        denied('repository', args)
        self.boot.space_ok = lambda _: False
        denied('diskFull', args)
        self.assertEqual([], self.calls)

    def test_dracut_failure_keeps_old_image(self):
        with patch('shutil.which', side_effect=lambda name: name == 'dracut'):
            self.boot.apply = lambda *args: 1
            with self.assertRaises(SystemExit), contextlib.redirect_stdout(io.StringIO()):
                self.boot.rebuild_image(NEW)
            self.assertEqual('working', self.image.read_text())
            self.assertEqual('working', self.old.read_text())

    def test_installer_reboot_guard(self):
        harness = SOURCE.rsplit('main "$@"', 1)[0] + r'''
given[upgrade]=yes
given[reboot]=yes
apt-get() { :; }
reboot_pending() { return 0; }
installation_boot() { echo old; }
keep_installer() { :; }
answers_file=/tmp/fixture
resume_unit=fixture
host_boot() { [ "$1" = installer ] && return "$2_code"; }
reboot() { echo WOULD_REBOOT; }
upgrade_system
'''
        for code in ('0', '1'):
            proc = subprocess.run(['bash', '-s'], input=harness.replace('$2_code', code),
                                  capture_output=True, text=True)
            self.assertEqual(int(code), proc.returncode, proc.stderr)
            self.assertEqual(code == '0', 'WOULD_REBOOT' in proc.stdout)
            self.assertEqual(code == '0', 'Reboot this server' in proc.stdout)
