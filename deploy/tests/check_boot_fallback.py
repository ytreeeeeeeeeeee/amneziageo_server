"""Boot a missing-initrd fixture and its repaired GRUB menu in isolated QEMU."""
import gzip
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from test_host_boot import BOOT


def kernel(path):
    if not path.name.startswith('vmlinuz-'):
        raise ValueError('Pass two vmlinuz-VERSION files, working kernel first')
    return path.name.removeprefix('vmlinuz-')


def run(directory, images):
    tree = directory / 'image'
    boot = tree / 'boot'
    grub = boot / 'grub'
    grub.mkdir(parents=True)
    old, new = map(kernel, images)
    for image in images:
        shutil.copyfile(image, boot / image.name)
    files = directory / 'rootfs'
    (files / 'bin').mkdir(parents=True)
    (files / 'dev').mkdir()
    shutil.copyfile(shutil.which('busybox'), files / 'bin/busybox')
    (files / 'bin/busybox').chmod(0o755)
    (files / 'bin/sh').symlink_to('busybox')
    (files / 'init').write_text('#!/bin/sh\necho BOOTED-$(/bin/busybox uname -r)\n/bin/busybox poweroff -f\n')
    (files / 'init').chmod(0o755)
    working = boot / ('initrd.img-' + old)
    with working.open('wb') as archive:
        subprocess.run(['cpio', '-o', '-H', 'newc'], input=b'bin\nbin/busybox\nbin/sh\ndev\ninit\n',
                       cwd=files, stdout=archive, check=True)
    working.write_bytes(gzip.compress(working.read_bytes()))
    script = directory / 'probe.py'
    script.write_text(BOOT.split("if __name__ == '__main__':")[0] + f"""
BOOT = Path({str(boot)!r})
GRUB = BOOT / 'grub/grub.cfg'
RUNNING = {old!r}
container = lambda: False
disk_drivers = lambda: set()
module_issues = lambda *args: []
os.geteuid = lambda: 0
emit_guard()
""")
    for repaired in (False, True):
        if repaired:
            shutil.copyfile(working, boot / ('initrd.img-' + new))
        config = grub / 'grub.cfg.new'
        config.write_text(f"""serial --speed=115200
terminal_output serial
set timeout=0
set default="0"
set menuentry_id_option=--id
menuentry 'Ubuntu' $menuentry_id_option 'gnulinux-simple-disk' {{
    linux /boot/vmlinuz-{new} quiet console=ttyS0 panic=2
    {"initrd /boot/initrd.img-" + new if repaired else ""}
}}
submenu 'Advanced options for Ubuntu' $menuentry_id_option 'gnulinux-advanced-disk' {{
  menuentry 'Previous' $menuentry_id_option 'gnulinux-{old}-advanced-disk' {{
    linux /boot/vmlinuz-{old} quiet console=ttyS0 panic=2
    initrd /boot/initrd.img-{old}
  }}
}}
""")
        with config.open('a') as out:
            subprocess.run([sys.executable, str(script)], stdout=out, check=True)
        if ('# AmneziaGeo fallback' in config.read_text()) == repaired:
            raise RuntimeError(config.read_text())
        subprocess.run(['grub-script-check', str(config)], check=True)
        config.rename(grub / 'grub.cfg')
        iso = directory / 'boot.iso'
        subprocess.run(['grub-mkrescue', '-o', str(iso), str(tree)], check=True)
        expected = new if repaired else old
        result = subprocess.run(['qemu-system-x86_64', '-accel', 'tcg', '-cpu', 'max', '-m', '320',
                                 '-display', 'none', '-serial', 'stdio', '-monitor', 'none', '-nic', 'none',
                                 '-no-reboot', '-boot', 'd', '-cdrom', str(iso)], capture_output=True, timeout=300)
        print(result.stdout.decode(errors='replace')[-1200:], flush=True)
        if ('BOOTED-' + expected).encode() not in result.stdout:
            raise RuntimeError('Expected ' + expected + ': ' + result.stderr.decode(errors='replace'))


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as scratch:
        run(Path(scratch), [Path(arg) for arg in sys.argv[1:]])
