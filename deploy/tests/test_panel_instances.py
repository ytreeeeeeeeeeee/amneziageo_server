"""Repeat installation through the host menu without changing the host."""
import json
import subprocess
import tempfile
import unittest
from pathlib import Path


MENU = Path(__file__).resolve().parents[1] / 'amneziageo-server'
FIXTURE = r"""
source <(head -n -1 "$0")
calls="$1/calls"
instances_dir="$1/panels"
data="$1/main"
self="$1/menu"
AMNEZIAGEO_KIND=package
updates_kind() { printf none; }
on_terminal() { return 0; }
need_docker() { :; }
module_loaded() { return 0; }
public_address() { printf vpn.example.org; }
manifest() { printf 'v2.0.0.0 2.0.0.0'; }
docker() {
  printf '%s\n' "$*" >>"$calls"
  if [ "$1" = compose ] && [ "${8:-}" = up ] && [ "${fail_start:-}" = yes ]; then return 1; fi
}
component_kind() { printf package; }
port_free() { [ "$2" != 8443 ] && [ "$1:$2" != udp:51820 ]; }
wait_panel() { :; }
first_admin() { echo "admin ${given[login]} $docker_dir"; }
first_endpoint() { echo "vpn ${given[endpoint]} $endpoints"; }
setting() { printf /path/; }
ssh_command() { :; }
cli() { echo "cli $*"; }
panel_state() { printf running; }
running_version() { echo 2.0.0.0; }
wait_version() { echo "updated ${instance:-main} $(kind) $data"; refresh_self; }
release_menu() { echo 'do not overwrite'; }
install_panel() { printf 'first install\n'; }
"""
ADD = r"""
given=([action]=add [go]=yes [instance]=lab [license]=yes [login]=user
       [endpoint]=yes [endpoint_host]=vpn.example.org [routing_defaults]=no)
"""


class PanelInstances(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.instance = self.root / 'panels/lab'
        (self.root / 'main').mkdir()
        (self.root / 'main/server.db').write_text('kept')
        (self.root / 'menu').write_text('host command')

    def run_menu(self, script, answers='', success=True):
        result = subprocess.run(['bash', '-c', FIXTURE + '\n' + script, str(MENU), str(self.root)],
                                input=answers, capture_output=True, timeout=15, text=True)
        self.assertEqual('kept', (self.root / 'main/server.db').read_text())
        self.assertEqual(success, result.returncode == 0, result.stdout + result.stderr)
        return result.stdout + result.stderr

    def test_interactive_cancel_and_eof(self):
        for answers in ('0\n', '', '1\nn\n', '2\nlab\ny\nstable\nadmin\n8444\nn\nn\nn\n'):
            with self.subTest(answers=answers):
                output = self.run_menu('install_host_run', answers)
                self.assertIn('Update an existing panel', output)
                self.assertIn('Install an additional panel', output)
                self.assertNotIn('cli update apply', output)
                self.assertFalse(self.instance.exists())

    def test_initial_and_resume_bypass_repeat_menu(self):
        for setup in ('AMNEZIAGEO_KIND=none', 'installation_resumed=1'):
            output = self.run_menu(setup + '; given[role]=panel; install_host_run')
            self.assertIn('first install', output)
            self.assertNotIn('Update an existing panel', output)

    def test_interactive_add_and_primary_update(self):
        output = self.run_menu('install_host_run', '2\nlab\ny\nstable\nadmin\n8444\nn\nn\ny\n')
        self.assertIn('admin admin', output)
        self.assertNotIn('51820', (self.instance / 'compose.yaml').read_text())
        output = self.run_menu('install_host_run', '1\nmain\ny\n')
        self.assertIn('updated main package', output)

    def test_project_network_and_roles_are_independent(self):
        self.run_menu(ADD + 'COMPOSE_PROJECT_NAME=unrelated; COMPOSE_FILE=/tmp/other; install_host_run')
        compose = (self.instance / 'compose.yaml').read_text()
        self.assertTrue(compose.startswith('name: amneziageo-instance-lab\n'))
        self.assertNotIn('network_mode: host', compose)
        for expected in ('Web__Listen__0: "*:8444"', '127.0.0.1:8444:8444/tcp', '51821:51821/udp',
                         '51821:51821/tcp', 'AMNEZIAGEO_INSTANCE: "lab"', '/var/run/docker.sock',
                         f'{self.instance}/settings:/etc/amneziageo-server',
                         f'{self.instance}/data:/var/lib/amneziageo-server',
                         f'{self.instance}/endpoints:/etc/amnezia/amneziawg'):
            self.assertIn(expected, compose)
        self.assertEqual(dict(Amnezia=True, Proxy=True, Updates=True, Subscriptions=True),
                         json.loads((self.instance / 'data/installed-roles.json').read_text()))
        self.assertIn('compose -p amneziageo-instance-lab -f compose.yaml --env-file .env up -d',
                      (self.root / 'calls').read_text())

    def test_select_by_name_or_number_and_reject_unknown(self):
        self.run_menu(ADD + 'install_host_run')
        for choice in ('lab', '2'):
            output = self.run_menu('install_host_run', f'1\n{choice}\ny\n')
            self.assertIn(f'updated lab docker {self.instance}/data', output)
            self.assertIn('cli update apply', output)
            self.assertEqual('host command', (self.root / 'menu').read_text())
        for choice in ('0', 'missing', '../lab', '3'):
            output = self.run_menu('install_host_run', f'1\n{choice}\ny\n', success=choice == '0')
            self.assertNotIn('cli update apply', output)

    def test_conflicts_and_invalid_names_do_not_replace_any_files(self):
        self.run_menu(ADD + 'install_host_run')
        config = self.instance / 'compose.yaml'
        before = config.read_bytes()
        for bad in ('given[port]=8443', 'given[port]=8444', 'given[port]=080', 'given[port]=51821',
                    'given[endpoint_port]=51820', 'given[endpoint_port]=8445', 'given[instance]=../x',
                    'given[instance]=lab', 'given[instance]=main', 'given[instance]=UPPER',
                    'docker() { echo occupied; }'):
            with self.subTest(bad=bad):
                self.run_menu(ADD + 'on_terminal() { return 1; }; given[instance]=other; ' + bad +
                              '; install_host_run', success=False)
                self.assertEqual(before, config.read_bytes())
                self.assertFalse((self.root / 'panels/other').exists())

    def test_failure_removes_only_the_new_project(self):
        self.run_menu(ADD + 'install_host_run')
        self.run_menu(ADD + 'given[instance]=new; fail_start=yes; install_host_run', success=False)
        self.assertTrue((self.instance / 'compose.yaml').exists())
        self.assertFalse((self.root / 'panels/new').exists())
        self.assertIn('compose -p amneziageo-instance-new -f compose.yaml --env-file .env down',
                      (self.root / 'calls').read_text())


    def test_explicit_target_is_required_for_an_answers_file(self):
        for target in ('', '1', 'other'):
            output = self.run_menu(f'answers_supplied=answers; given[action]=update; given[instance]={target}; '
                                   'given[go]=yes; install_host_run', success=False)
            self.assertNotIn('cli update apply', output)
        output = self.run_menu('answers_supplied=answers; given[action]=update; given[instance]=main; '
                               'given[go]=yes; install_host_run')
        self.assertIn('updated main package', output)

    def test_repeat_install_after_cancel_asks_again(self):
        output = self.run_menu('answers_file="$1/answers"; given[go]=yes; menu_install; menu_install', '0\n1\nn\n')
        self.assertEqual(2, output.count('Update an existing panel'))
        self.assertNotIn('cli update apply', output)

    def test_primary_docker_and_stopped_named_panel(self):
        output = self.run_menu('AMNEZIAGEO_KIND=docker; install_host_run', '1\ny\n')
        self.assertIn('updated main docker', output)
        self.run_menu(ADD + 'install_host_run')
        output = self.run_menu('panel_state() { echo stopped; }; install_host_run', '1\nlab\ny\n', success=False)
        self.assertIn(f'docker compose -f {self.instance}/compose.yaml up -d', output)
        self.assertNotIn('cli update apply', output)

    def test_preserve_component_and_standalone_update_paths(self):
        result = self.run_menu('install_components() { echo selected-components; }; install_host_run', '3\n')
        self.assertIn('selected-components', result)
        result = self.run_menu('AMNEZIAGEO_KIND=none; updates_kind() { echo package; }; '
                               'updates_channel() { echo beta; }; updates_update() { echo "update $1"; }; '
                               'install_host_run', '1\ny\n')
        self.assertIn('update beta', result)
        self.assertNotIn('cli update apply', result)

    def test_missing_manifest_preserves_primary(self):
        self.run_menu(ADD + 'manifest() { return 1; }; install_host_run', success=False)
        self.assertFalse(self.instance.exists())
        self.assertNotIn(' down', (self.root / 'calls').read_text())
