# Putting the panel on a server

The panel goes on a server that carries AmneziaWG in the kernel. It takes the clients over, and it raises
the interfaces of the endpoints itself: the key, the port and the obfuscation go into the kernel, the
address ranges onto the interface, the masquerade and the closed ranges into the firewall. A host that has
been raising its interfaces with `awg-quick` hands them over whole.

This page puts the panel on as a package. The same panel goes on as a container, see [docker.md](docker.md).
A guide in Russian that takes a bare Debian 12 to a running panel, step by step, is
[ru/install-debian12.md](ru/install-debian12.md).

## The menu

Every release carries `amneziageo-server`, a script that puts the panel on a bare Debian or Ubuntu host and
looks after it there. As root:

```
curl -fsSL https://github.com/ytreeeeeeeeeeee/amneziageo_server/releases/latest/download/amneziageo-server \
  -o /usr/local/bin/amneziageo-server
chmod 755 /usr/local/bin/amneziageo-server
amneziageo-server install
```

For a beta-only fork, download the `amneziageo-server` asset from the chosen release tag and select
the beta channel during installation. The `latest` download URL resolves to a stable release.

`install` offers the panel, the standalone client updates server, or [all or selected standalone components](#install-standalone-components).
For the panel it looks the host over first and
prints what it carries: the system and the kernel, the upgrades waiting,
the module of AmneziaWG, memory and disk, Docker and its containers, forwarding and BBR, ufw, the ports taken and the
services behind them, the interfaces of AmneziaWG and WireGuard, the certificates of Let's Encrypt. It stops on what
the panel cannot live with: a release missing for the architecture, a container host without the module. The first
question is a package or a container. The native package requires glibc 2.34 or newer and nftables that can validate
the panel's routing rules. Debian 12 and Ubuntu 22.04 meet these requirements with their standard packages. Ubuntu
20.04 must be upgraded to install the native package. The installer checks glibc and any installed `nft` before
applying the plan. It also checks `nft` after installing the dependencies, before changing forwarding or installing
the panel. Docker uses the libraries and firewall tools in its image.

A container takes Docker with its compose plugin and a running daemon: where
the host lacks one of them, the script prints the commands that put it on from the repository of Docker and stops
before it changes anything, and the same command goes on once it is on. Then it asks everything at once: first the consent to the terms of use ([terms.md](terms.md)), then for a
container the directory of `compose.yaml` and whether the command goes on the host among it, then on a terminal
whether a short command of the menu goes on the host and its name, `ag-s` by default, the answers of the
look as defaults, prints the plan and, once
told to go on, upgrades the system, rebooting when a new kernel comes and continuing automatically at boot with the same answers, puts on the module from the PPA of Amnezia when the kernel lacks it, turns forwarding on now and at boot,
with `accept_ra = 2` for the interface the router advertises the IPv6 route on, turns BBR on, lets the packets of
the clients past the drop Docker puts on forwarding, checks the release against the key the releases are signed
with and puts it on as a package or a container, makes the first administrator with a temporary
password, gets a certificate of Let's Encrypt for the name of the server or takes the one the host holds for it, opens
the panel on every address, makes the first endpoint, with a range of unique local IPv6 addresses for its clients
on a host that carries a global IPv6 address, keeps the resolver of the clients off when the answers ask for it and makes the
first client through the API, opens the ports in ufw or turns ufw on with ssh and what already listens kept open,
for a container letting the clients of the first endpoint and their DNS to the server through ufw as well, since
the panel gives ufw no rules from a container, offers to let in the clients of any endpoint that ufw still keeps from
the resolver, and checks the panel, the certificate and the endpoint. It ends
with the directory of `compose.yaml`, the ports the panel and the endpoint hold, the IPv6 of the host and the
command of the menu with its short command. The
configuration of the client goes to `/root`, and to the terminal as a QR code when asked. The package puts the script
into `/usr/local/bin` with every release it installs, and a container when asked to, see [docker.md](docker.md#the-menu).
The short command is a link to it in the same directory: the installation leaves a name another command or the shell
holds alone and asks for another one, an update leaves the link be, `uninstall` takes it off, and
`ln -s /usr/local/bin/amneziageo-server /usr/local/bin/ag-s` puts one on a host installed without it.
Given a backup a panel downloaded, it starts the panel on that
database instead of making an administrator and an endpoint, see [Moving to another server](#moving-to-another-server).

### Running the installer again

Run `amneziageo-server install` on the host. If a panel is installed as a system service or a Compose project,
choose **Update an existing panel** or **Install an additional panel (Docker Compose)**. To update, select
`main` or a named panel and confirm. Only that panel uses its current update channel. Option 3 still
installs other components. Enter or 0 at the first prompt cancels the operation.

An additional panel needs Docker and its Compose plugin. Give it a unique name such as `lab`, pick a channel,
and confirm the ports. Each project under `/opt/amneziageo-instances/<name>` has a separate bridge network,
database, signing key and interface directory. Its web port is published on host loopback only. Use the SSH
command and URL printed at the end. As in the primary Docker installation, the Docker socket is mounted for
updates. Use this setup only for panels with trusted administrators.

To create the first VPN interface, load the AmneziaWG module on the host and choose a separate TCP and UDP
port when prompted. If you add interfaces later, publish their ports in the project's `compose.yaml` and run
`docker compose up -d` in that directory. The host command `amneziageo-server update` continues to target
the primary panel.

### Answer files

`install --answers <file>` takes the answers from a file of `key=value` lines and asks only for what it lacks; with
every key the installation runs without a question:

| Key | Answer |
|---|---|
| `action` | On a host with a panel, `update` or `add`. Set `go=yes` to confirm. Omit this key on first install. |
| `instance` | For `update`, `main` or the installed name. For `add`, a new name of 1-31 lower-case letters, digits or hyphens starting with a letter. The name `main` is reserved. |
| `role` | `panel`, `updates`, `full` or `components` |
| `components` | `all` or a comma-separated selection of `amnezia`, `updates`, `subscriptions` and `proxy` when `role=components` |
| `upgrade` | `yes` upgrades the system first |
| `kind` | `package` or `docker` |
| `channel` | `stable`, `beta` or `test` |
| `restore` | a backup to put the panel on, empty for a fresh panel |
| `routing_defaults` | `yes` adds the bundled address groups and client routing presets when installing AmneziaGeo; `no` leaves both collections empty |
| `bbr` | `yes` turns BBR on |
| `docker_dir` | the directory of `compose.yaml` of a container, new or empty, `/opt/amneziageo-docker` by default |
| `host_menu` | `yes` puts the menu on the host of a container as `/usr/local/bin/amneziageo-server`, `no` leaves it in the container alone |
| `shortcut` | the name of the short command of the menu, a link to `/usr/local/bin/amneziageo-server`, like `ag-s`; empty for none; without it and without a terminal none |
| `login` | the first administrator |
| `host_admin` | `yes` makes the first administrator stand for the user of the host its login names (a package alone), `no` asks for another login |
| `generate` | `yes` makes up a temporary password and prints it once, `no` asks for one |
| `domain` | the name of the server for a certificate of Let's Encrypt, empty for none |
| `email`, `terms` | the email for Let's Encrypt, empty for none; `yes` agrees to its terms |
| `license` | `yes` accepts the terms of use of the server, see [terms.md](terms.md); without it and without a terminal the installation stops |
| `port` | the TCP port of the panel |
| `everywhere` | `yes` opens the panel on every address without a certificate |
| `endpoint` | `yes` makes the first endpoint of `endpoint_name`, `endpoint_port`, `endpoint_host` and `websocket` |
| `endpoint_host` | the address clients reach the endpoint at; without it the name of the server, or the address of the host when it is public, and a question when there is neither |
| `client`, `qr` | the name of the first client, empty for none; `yes` shows its configuration as a QR code |
| `resolver` | `no` keeps the resolver off; without it or with `yes` the resolver runs whenever the routing needs it, see [dns.md](dns.md#turning-the-resolver-on) |
| `ipv6_range` | the range of IPv6 of the clients of the first endpoint, its first address the endpoint's, like `fd3a:4b5c:6d7e::1/64`; empty for none; without it a range of its own on a host with a global IPv6 address |
| `ufw` | `yes` opens the ports in an active ufw or turns ufw on |
| `resolver_ufw` | `yes` lets the clients of the endpoints that ufw keeps from the resolver reach it, `no` leaves ufw as it is |
| `reboot` | `yes` reboots after an upgrade only when the boot check passes |
| `module_updates` | `yes` checks the Amnezia PPA for an update to `amneziawg-dkms` before scheduled system upgrades. Default `no` |
| `boot_guard` | `yes` adds a GRUB fallback to the running kernel. Requires the host menu and a standard GRUB installation. Default `no` |
| `go` | `yes` goes on past the plan |

### Checking the next boot

Before rebooting, run `sudo amneziageo-server boot-check` on the host or open **Settings → Diagnostics → Server startup**.
The overview links to diagnostics when it detects a problem. The check reads GRUB and its environment, the
kernel image, initrd and storage drivers, the package state and AmneziaWG for the selected kernel.
It reports the running kernel, the next boot and the repair target separately. An explicit menu selection,
a saved entry and a one-time boot can select an older kernel. A custom bootloader, unreadable menu or
unavailable host is an inconclusive result. Check the host console before rebooting in those cases.
The installer stops its reboot when the check fails or cannot confirm readiness. A fresh install can
check the boot files before installing AmneziaWG. Third-party reboot tools are outside this check.

**Existing hosts.** With the current host menu installed, opt into either protection separately.
Run these commands on the host, including when the panel runs in Docker.

```sh
sudo amneziageo-server module-updates enable
sudo amneziageo-server boot-guard enable
sudo amneziageo-server boot-check
```

* `module-updates enable` checks the signed PPA and adds a pre-start action to
  `apt-daily-upgrade.service`. It checks only `amneziawg-dkms` and respects APT holds.
  The scheduled Ubuntu upgrade can continue when the module source is offline. The list of
  unattended upgrade origins stays unchanged. For a manual upgrade use `module-updates run` first.
  Use `module-updates source` to check and migrate an old installer source separately. Ubuntu uses
  the release codename. Debian 12 and 13 use the architecture-independent package from noble.
  Resolve custom or conflicting sources manually. Keep signature checks enabled.
* `boot-guard enable` adds `/etc/grub.d/41_amneziageo` and runs `update-grub`. When the standard
  first GRUB entry is incomplete, the hook selects the running kernel if it has a usable entry and
  initrd. It uses menu IDs in the newly generated `/boot/grub/grub.cfg.new`. Keep the working kernel
  installed. The hook leaves explicit boot choices alone. Once the new kernel passes, regenerate
  GRUB to clear the fallback. Replace `enable` with `disable` to remove either integration.
  Disabling the guard regenerates the menu, so check the default first.

### Recovering a kernel update

If the host is already offline, open the VM or provider console. In GRUB open **Advanced options for Ubuntu**
(or Debian) and boot the previous working kernel once. Check `uname -r`, `df -h /boot /var` and
`sudo dpkg --audit`. Keep that kernel and its initrd while repairing the new one.

In diagnostics, review the target kernel and each action, then confirm as an administrator.
From a host terminal, `sudo amneziageo-server boot-repair` offers the same plan. In Docker use the host terminal.
If the host menu is missing, use the matching release's `deploy/amneziageo-server` on the host.
Wait for APT to finish and free disk space if needed. Install matching kernel headers when missing.
When DKMS fails, inspect `/var/lib/dkms/amneziawg/*/build/make.log` and check for a compatible package.
The plan can upgrade the module, finish pending package configuration with `dpkg --configure -a`,
build AmneziaWG, recreate the target initrd with dracut or initramfs-tools and run `update-grub`.
Check unrelated pending packages before confirming. Repair never reboots the machine.
If the working image itself is damaged, use the console and a known-good alternate kernel.

Wait for the final check. Confirm the next kernel and a ready status before a manual reboot.
Afterwards verify SSH, `uname -r`, `sudo dpkg --audit`, `modinfo amneziawg` and a VPN handshake.
If a fallback remains selected, investigate the reported target before removing the old kernel.

### Continuing after an installation reboot

A reboot during installation does not mean that the server is ready. Before rebooting, the installer
saves its answers in `/root/.amneziageo-install` (mode 600), its executable copy in
`/root/.amneziageo-install.sh` (mode 700), and enables the one-shot systemd unit
`amneziageo-install.service`. If you chose your own administrator password, enter and confirm it before
reboot; it is kept only in the private checkpoint until the administrator is created.

1. Answer the reboot question. SSH disconnects when the server reboots. If you answer no, run `reboot`
   when ready; continuation does not bypass a required reboot.
2. At boot, systemd continues the installation after `network-online.target`, with the saved answers.
   You do not need to start the installer over SSH.
3. Reconnect as root (`sudo -i`) and check progress:

   ```sh
   systemctl status amneziageo-install.service --no-pager
   tail -f /root/.amneziageo-install.log
   ```

4. When `/root/.amneziageo-install.status` says `done`, read the final address and login details:

   ```sh
   cat /root/.amneziageo-install.log
   ```

The log may contain the temporary administrator password, update token and first client details. It and
the status file have mode 600 and remain available to root. The system journal does not receive the
installer's output. A root login prints the result location; the completion reminder is removed after
that first login. Do not publish the log or checkpoint.

On success, the installer disables and removes its temporary unit, saved executable and answers.
The installation is not repeated on later boots. On failure, the checkpoint is retained and the status
is `failed:<code>`. There is no rapid restart loop. Read the private log, fix the error, and retry as root:

```sh
/root/.amneziageo-install.sh install --resume
```

`amneziageo-server install --resume` also works when that command is available. A concurrent manual or
boot attempt is refused by the installation lock. Once a resumed run has created its administrator,
the checkpoint preserves that fact and its generated temporary password for later continuation.
Supported `AMNEZIAGEO_*` layout overrides are retained in the private checkpoint as well. A successful
manual retry updates the status to `done` and records its generated login details in the private log.
Older checkpoints still support manual `--resume` and `--answers`; if another reboot is required,
the current installer arms the automatic boot continuation. Automatic continuation requires working
systemd: failure to enable the unit stops the installer before reboot.

### After rebooting an installed server

There is no need to run `install` again after a normal reboot of an already completed installation.
Package services enabled during installation start through systemd. Check only the components installed:

| Component | Package service | Check |
|---|---|---|
| VPN server and its panel | `amneziageo-server` | `systemctl is-active amneziageo-server` |
| Independent proxy service | `amneziageo-proxy` | `systemctl is-active amneziageo-proxy` |
| Independent client updates server | `amneziageo-updates` | `systemctl is-active amneziageo-updates` |
| Independent subscriptions server | `amneziageo-subscriptions` | `systemctl is-active amneziageo-subscriptions` |
| Legacy subscriptions listener | `amneziageo-configs` | `systemctl is-active amneziageo-configs` |

The VPN service raises its configured enabled interfaces and routing itself; do not also start `awg-quick`
for those same interfaces. A proxy hosted inside the panel follows the panel service. The independent proxy
service applies to a standalone installation.

For a package, check `systemctl is-enabled <service>`, then `systemctl status <service> --no-pager` and
`journalctl -u <service> -b --no-pager -n 100`. Start a stopped service with `systemctl start <service>` after
reading the failure. If autostart was deliberately disabled, it remains disabled; re-enable it only when wanted.

For Docker, the generated compose file uses `restart: unless-stopped`. Check the Docker daemon first with
`systemctl is-active docker`, then `docker compose -f <saved-directory>/compose.yaml ps` and
`docker compose -f <saved-directory>/compose.yaml logs --tail 100`. A container explicitly stopped before
reboot remains stopped; `docker compose -f <saved-directory>/compose.yaml up -d` starts the existing project.
Use the directory printed at installation, rather than creating a second compose project.

Finally, run `amneziageo-server status` and `amneziageo-server settings` where the host menu is installed,
open the existing panel URL and check the enabled interfaces/proxies. For a kernel upgrade, also check
`uname -r` and `lsmod | grep amneziawg` on a VPN host. Read the service log if a module or interface did
not return; repeating installation or creating duplicate interfaces is not the recovery step.

### Bundled routing lists

A fresh proxy installation asks whether to add routing lists and presets for YouTube, Discord, Instagram,
Facebook, WhatsApp, Telegram and X (Twitter). The domain lists and client application entries ship with the
server. Installation and restoration do not download external routing lists or geo databases.

The menu beside **Add** in **Routing → Address groups** restores missing server groups. The menu in
**Clients → Presets** restores missing client presets. The utility restores both collections:

```sh
AmneziaGeo.Server.Cli routing defaults
```

Restoration keeps existing records, including renamed defaults, their contents, DNS settings and template
assignments. A user list with the same name remains intact; the bundled list receives a separate name.
Client presets send their entries through the VPN tunnel. Select them in the desired client templates to
distribute them. Server groups can be selected in routing rules. Restoration does not create or enable rules,
change template selections, or configure a remote outbound. Updating the server does not restore deleted
defaults automatically; restoring a backup keeps the backed-up routing state.

Without arguments the script opens a menu, over ssh as well: updates and the way back, copies of the database,
the address, the port and the path of the panel, users and tokens, the service and its log, certificates, the
firewall, endpoints, websocket fronts, BBR and the resolver of the clients. Its items go as commands too:

| Command | Does |
|---|---|
| `install` | asks what goes on the host, looks it over, asks what the panel or the client updates server needs and puts it on |
| `install --restore <file>` | puts the panel on the host on a backup a panel downloaded |
| `install --answers <file>` | puts the panel on the host with the answers of a file |
| `install --resume` | continues the unfinished installation with its saved answers |
| `restore <file>` | puts a backup a panel downloaded in place of the database |
| `update`, `update beta` | install the latest release from the current channel or from Beta, respectively |
| `update channel [stable\|beta\|test]` | show or select the [panel update channel](updates.md#release-sources) |
| `rollback` | goes back to the release before |
| `uninstall` | takes the panel off the host, its database and settings when asked to, the short commands of the menu with it |
| `settings` | what the panel answers under, its endpoints and what the host carries |
| `start`, `stop`, `restart`, `status`, `log` | the service |
| `enable`, `disable` | whether the panel starts with the host |
| `bbr on`, `bbr off` | BBR with the `fq` queue for TCP, now and at boot |
| `dns on`, `dns off` | the resolver of the clients: on runs it whenever the routing needs it; `dns` alone shows it and asks |
| `dns open` | lets the clients of the endpoints that ufw keeps from the resolver reach it |

Any other command goes to the console of the panel, as in `amneziageo-server user list` or
`amneziageo-server panel show`; `amneziageo-server help` lists them.

## Install standalone components

Choose **Full installation** for AmneziaGeo, updates, subscriptions and proxy. **Selected components**
accepts any nonempty selection. AmneziaGeo provides VPN interfaces, clients, configuration generation
and routing. Without `amnezia`, the other services can run on a host without VPN or the panel.

For unattended installation, save these answers and run `amneziageo-server install --answers components.txt`.

```text
role=components
components=subscriptions,proxy
kind=package
channel=stable
license=yes
go=yes
```

Use `role=full` to select all four roles. Set `kind=docker` for Compose. When the selection includes
`amnezia`, also supply the panel answers above. The panel hosts the selected local services. Native
installations use the proxy daemon for isolated processes. Update distribution stays off until enabled.
To enable it, open **Updates**, turn on **Hand out updates to clients** and click **Save**.
**Default source for clients** sets the client's preferred source. It does not start distribution.
If **Updates** is missing, install the update server under **Settings → Servers** on this server.
For a standalone service on the panel host, use **Start** on the **Updates** page.

Upgrading the panel preserves the saved choice. Repeating the installation keeps the data and startup
settings of existing standalone roles.

| Role | Default port | Persistent data |
| --- | --- | --- |
| `amnezia` | 8443 (panel) | `/var/lib/amneziageo-server` |
| `updates` | 8445 or the next available port | `/var/lib/amneziageo-updates` |
| `subscriptions` | 2096 or the next available port (loopback) | `/var/lib/amneziageo-subscriptions` |
| `proxy` | Per listener | `/var/lib/amneziageo-proxy` |

Run `amneziageo-server` to see the installed roles and their current state. A stopped role remains in the
menu. Open a role to start or stop it or view its logs. **Install** is available for adding roles.
Open **Settings → Linked servers → This server** in the panel to see installed roles, their installation type and runtime state.
Administrators can start or stop standalone roles from their pages.
Run the terminal menu on the Docker host. The web panel in Docker manages Docker roles through
its existing Docker socket. Use the host terminal menu to manage native services on a mixed host.

Fresh standalone subscriptions and updates start disabled. The native proxy starts with an empty catalog. Start its Docker service from the menu. The updates server keeps its management token and
web path in `/etc/amneziageo-updates/token` and `/etc/amneziageo-updates/web-path`. Start or stop one role
and check the state as root.

```bash
amneziageo-server components start subscriptions
amneziageo-server components stop subscriptions
amneziageo-server components status --json
```

The status object reports `amnezia`, `updates`, `subscriptions` and `proxy`. The `configs` field remains for older callers. Each has `installed` and
`autostart` booleans, a `kind` of `package`, `docker`, `local` or `none`, and a `state` of
`running`, `stopped`, `unknown` or `not installed`. An installed Docker role reports `unknown` when the
engine cannot report its state or the container is paused or transitioning.

The subscriptions server generates a self-signed certificate for local access. Edit
`/etc/amneziageo-<role>/<role>.env` to set the listen address, port and PEM certificate for clients.
For Docker, put the certificate and key in that role's mounted `/etc/amneziageo-<role>` directory.
With native packages, the service account `amneziageo-<role>` needs read access to its TLS files.
Use a certificate trusted by the clients and matching their hostname. See the [subscriptions server](subscriptions.md#standalone-subscription-server)
and [configurations server](configurations.md) guides for publication commands.

### Upgrade an existing panel

On its first start after an upgrade, an existing panel registers its embedded update, subscription,
and proxy services according to the existing settings. Keep the existing database and release directory
in place. Clients continue to use their existing URLs, TLS settings and access credentials.
A standalone server already installed on the host keeps its own service, data and address and remains
the managed instance for its role.

A local component uses the panel's startup policy. Its component page links to the existing settings.
Subscription and configuration delivery for legacy URLs share the subscription listener. The panel
records the local registration once in its database, including when a legacy database is restored.
On a new host the old `configs` selection requests subscriptions. On an existing `amneziageo-configs`
host, use `role=components` and `components=configs` with its existing installation mode to update
the [legacy listener](configurations.md). Selecting `subscriptions` alone reuses the legacy listener
if no other subscription service exists. Neither operation moves the data or changes the TLS settings
and URLs. When both listeners exist, their stores and service controls remain separate.

## The client updates server alone

The second answer of the first question, `2. Client updates server` (`role=updates` in a file of answers), puts on a
host of its own the server the releases of the client lie on: the apps download them from it, the panels name it to
their apps with the source `Address` and change its releases with its token. It takes no AmneziaWG, no forwarding
and no panel. The **Selected components** choice can add
standalone roles to a panel host or to an existing standalone installation.
The look over the host is shorter, and the questions are the terms of use, a package or a container, the short
command of the menu, the upgrade of the system, the channel, the name of the server for a certificate of Let's
Encrypt (empty for a certificate of its own), the port, 8445 or the first free one above it, and ufw. It ends with
the address of the releases, the address of the web interface and, the first time, the token.

A fresh package or Docker installation leaves the service stopped with autostart disabled. Run
`amneziageo-server components start updates` or choose `10. Start` under **Client Updates Service**
to start serving releases. Run `amneziageo-server enable` on a host without the panel, or choose
`15. Enable Autostart` under **Client Updates Service**, to start the service at boot. Updates preserve the running state and the
autostart setting.

| | Package | Container |
|---|---|---|
| the program | `/opt/amneziageo-updates/releases/<release>`, `current` and `previous` links to two of them | the image `ghcr.io/ytreeeeeeeeeeee/amneziageo-updates`, the compose project in `/opt/amneziageo-updates` on the network of the host |
| the service | `amneziageo-updates.service` | the container `amneziageo-updates` |
| the releases of the client | `/var/lib/amneziageo-updates` | the same, mounted |
| the settings | `/etc/amneziageo-updates/updates.env`: `Updates__Listen__0` and the certificate | the same, mounted |
| the token, the path of the web interface | `token`, `web-path` in `/etc/amneziageo-updates` | the same |

The releases answer at the root of the port, `https://<name>:<port>/`. The web interface answers under a path of
sixteen letters and digits, `https://<name>:<port>/<path>/`. Sign in with the server token to manage
releases and [synchronize installers](outbounds.md#synchronize-client-installers). Open **Client Updates
Service** or run `amneziageo-server updates` for install, update, update to a beta, roll back, uninstall,
a new token, a new path of the web interface, the port, the settings, start, stop, restart, the status, the log,
the autostart, the certificates of Let's Encrypt and the firewall. On a host without the panel its items go as
commands too: `update`, `update beta`, `rollback`, `uninstall`, `settings`,
`start`, `stop`, `restart`, `status`, `log`, `enable`, `disable`, `token`, `path`.

On either a panel or a standalone host, `amneziageo-server updates status --json` reports `installed` and
`autostart` as booleans. The `kind` is `package`, `docker` or `none`. The `state` is `running`, `stopped`,
`unknown` or `not installed`. A stopped component is still installed.

`./deploy/publish.sh --updates` builds its package, `out/amneziageo-updates.tar.gz`, with the runtime inside it; the
`install.sh` in it puts the package on as above, `--rollback` goes back a release. The guide of the site is at
<https://bor-project.github.io/amneziageo_server/service/recipes/updates-service.html>.

The update server can [exchange release catalogs with linked servers](outbounds.md#exchange-catalogs-from-standalone-update-servers)
through its own HTTPS listener. Use its local federation CLI to pair it, compare releases and
[synchronize client installers](outbounds.md#synchronize-client-installers).

### Certificates for the standalone updates server

Set `Updates__CertificateCatalog` in `updates.env` to the path of a TLS manifest. Restart the package service or
recreate its container to read the setting. For a container, keep the manifest and any local PEM files under the
mounted `/etc/amneziageo-updates` directory.
Paths in the manifest can be absolute or relative to the manifest. The service reloads the manifest and the files
it names every five seconds. Replace the manifest atomically when editing it.

```json
{
  "version": 1,
  "certificates": {
    "1": { "chainPath": "tls/fullchain.pem", "keyPath": "tls/privkey.pem" }
  },
  "bindings": [
    { "certificateId": 1, "transport": "tcp", "address": "*", "port": 8445, "serverName": "updates.example.org" }
  ]
}
```

A binding selects the certificate for its local IP address, port and SNI. Use `*` for any local IP address and an
empty `serverName` for the default on that listener. A named binding takes precedence over a default. For the same
name, an exact local IP takes precedence over `*`. When no catalog binding applies, the service uses its existing
`Updates__Certificate` and `Updates__CertificateKey` settings or its existing self-signed certificate. With a combined
PEM, omit `keyPath`. Keep private keys readable by the service and restricted to its administrator.

The rest of this page puts the panel on by hand.

## Build the package

On the machine the code lives on:

```
./deploy/publish.sh
```

It builds the panel, publishes the server and the console for `linux-x64` with the runtime inside them and
writes `out/amneziageo-server.tar.gz`, about 50 MB. The server needs no .NET installed. The websocket tool goes in
static, built against musl, so it runs on any glibc of the host; what that build takes is in
[The websocket proxy](submodules.md#the-websocket-proxy). `./deploy/publish.sh --ui`
builds the web interface alone into `out/amneziageo-web.tar.gz`, see [Only the web interface](#only-the-web-interface).

A package is a release named after the time it was built and the commit it was built from, as in
`20260911-201500-b0c285f`.

## Put it on the host

```
scp out/amneziageo-server.tar.gz root@<host>:/root/
ssh root@<host>
tar xzf /root/amneziageo-server.tar.gz -C /root
/root/amneziageo-server/install.sh
```

The script puts the release under `/opt/amneziageo-server`, makes `/var/lib/amneziageo-server` for the database
and the geo files, `/etc/amneziageo-server` for the signing key, and installs the service. It does not start
it: the first administrator comes first.

```
/opt/amneziageo-server/AmneziaGeo.Server.Cli init
systemctl start amneziageo-server
```

## Reach it

The service listens on `127.0.0.1:8443` alone, so the panel is not on the network of the host:

```
ssh -N -L 8443:127.0.0.1:8443 root@<host>
```

Then `http://localhost:8443/`. The address, the port, the path and the domain move from the **Settings**
page of the panel afterwards, see [serving.md](serving.md).

## Under a certificate

`/etc/amneziageo-server/server.env` is read by the service and holds what the panel starts under. Naming a
certificate there puts the panel on the network of the host over TLS:

```
Web__Listen__0=*:8443
Web__Certificate=/etc/letsencrypt/live/<host>/fullchain.pem
Web__CertificateKey=/etc/letsencrypt/live/<host>/privkey.pem
```

`systemctl restart amneziageo-server` takes the change. The chain itself is read again whenever it is
renewed on disk. The panel names the same certificate by a pair of paths, on the **Settings** page.

The certificate needs an RSA key, so that its chain reaches ISRG Root X1, the root every Android since 7.1 holds:
see [A certificate older Android trusts](https://bor-project.github.io/amneziageo_server/service/recipes/android-certificate.html).

### Listener certificates

Open **Settings → Certificates** to add the paths of an existing PEM chain and key or issue a self-signed
certificate. Issuance accepts DNS names and IPv4 or IPv6 addresses. The DNS names and IP addresses become
subject alternative names. Clients that use a self-signed certificate need to trust it explicitly.

Assign the certificate to the service's local address, port and TLS transport. Use `*` for any local address,
`TCP` for HTTPS and WebSocket, and `QUIC` for the WebTransport proxy. Enter the TLS name for a named
assignment or leave it empty for the listener's default. All services on that address and port use one
certificate for the same TLS name. HTTP paths continue to identify services after the TLS handshake.

A named assignment takes precedence over the old certificate for that name. Other existing certificates
are still available as before. Connections with unknown or absent SNI use the listener default when set.
The upgrade adds saved certificate paths to the catalog and keeps existing listener settings in effect.

On a package installation the same catalog can be managed with the server utility:

```bash
AmneziaGeo.Server.Cli certificate list
AmneziaGeo.Server.Cli certificate issue --name "Test panel" --names "panel.example.org,192.0.2.10" --days 90
AmneziaGeo.Server.Cli certificate bind 1 --transport tcp --address '*' --port 8443 --sni panel.example.org
AmneziaGeo.Server.Cli certificate bindings
```

Substitute the certificate ID shown after issuing it. Use `certificate add --name <name> --certificate <chain>
--key <key>` for an existing pair, `certificate replace <id>` with the same options to change its material, and
`certificate unbind <id>` with the original binding options to remove its assignment. The CLI and panel both
protect certificates that are still assigned. Renewal can replace the PEM files at the configured paths.

A database backup contains the catalog and paths. Keep the referenced files, including the `tls-certificates`
directory next to the database for generated keys, when transferring to another host. Keep their permissions
and restore them at the recorded paths before applying the database.

A standalone proxy can read the same JSON manifest type as the standalone updates server using
`--certificate-catalog <file>` or the `PROXY_CERTIFICATE_CATALOG` environment variable. Use `tcp` for
WebSocket and HTTP and `udp` for QUIC in the manifest. Set permissions so the proxy can read the specified
files. Existing proxy catalog certificate paths remain supported. To export the assignments for a particular
listener from the panel database, use `AmneziaGeo.Server.Cli certificate manifest <file> --transport <tcp|quic>
--port <port>`. Repeat the export after editing the assignments. When the standalone service uses another
host or container, place the files at the paths the manifest names inside that host or container.

## Take the clients the host carries

For every interface of the host:

```
cd /opt/amneziageo-server
./AmneziaGeo.Server.Cli import endpoint /etc/amnezia/amneziawg/awg1.conf --host <the address clients use>
./AmneziaGeo.Server.Cli import clients /root/awg-clients.json --endpoint awg1 --v6 <the prefix of the host>
```

When the host keeps no file of its own, the peers of the interface file carry the names and the addresses:

```
./AmneziaGeo.Server.Cli import peers /etc/amnezia/amneziawg/awg1.conf --endpoint awg1
```

Such a client carries no private key, so the panel manages it but hands out no file for it; a client that
needs a file of its own is made anew.

Then open the panel and press the button that puts the clients on the host: it answers with what every
interface took and with the peers the panel does not hold.

## Taking the interfaces over from awg-quick

Read the endpoints and the clients out of the interface files first, and check them in the panel. Then stop
the old units and start the service:

```
systemctl disable --now awg-quick@awg0 awg-quick@awg1
systemctl start amneziageo-server
```

The endpoints keep the keys, the ports, the addresses and the obfuscation the files carried, so clients come
back on their own with the files they already hold. What the `PostUp` lines of the old files used to reject
belongs in `Closed to clients` of every endpoint, and what they masqueraded is the NAT switch beside it.

The old files stay where they are, so `systemctl enable --now awg-quick@awg0` brings the host back to what
it was, once the service is stopped.

## Before the panel is the one in charge

Whatever was managing the peers until now has to stop, or the two will undo each other:

| Host | What to stop |
|---|---|
| bor | `/root/awgctl.py`, which rewrites the interface files out of `/root/awg-clients.json` |
| myvpn-ru | `awg-sync.timer` and `xui2kernel.py`, which pour the clients of x-ui into the kernel every minute |

Keep a copy of what the host held before the move: the database of the panel is at
`/var/lib/amneziageo-server/server.db`, and the files it took the clients from are worth keeping as they
were.

## What the service holds

| Path | Holds |
|---|---|
| `/opt/amneziageo-server` | the releases of the server, the console and the panel, see [What the host keeps](#what-the-host-keeps) |
| `/var/lib/amneziageo-server/server.db` | accounts, endpoints, clients, rules |
| `/var/lib/amneziageo-server/geo` | the geo databases, when they are used |
| `/etc/amneziageo-server/signing.pem` | the key the tokens are signed with |
| `/etc/systemd/system/amneziageo-server.service` | the service |

The service runs as root: reading and writing an interface needs `CAP_NET_ADMIN`, and the interface files
belong to root. An account of its own with `AmbientCapabilities=CAP_NET_ADMIN` and the files handed over to
it does the same job.

## Keeping it up to date

The panel puts a newer release on by itself from its `Overview`, see [updates.md](updates.md); it runs the
`install.sh` of the new package the way this section describes, and `amneziageo-server update` asks it for the
same from the shell. By hand, build a new package, copy it over and
run its `install.sh`, the same way as the first time. The interfaces and
their clients live in the kernel and do not go down with the server, so the clients keep their connections
through an update.

### The whole panel

The script puts the new release next to the running one, stops the server, copies the database aside, points
`current` at the new release and starts the server on it. It waits until the server says it is up and watches it
for five more seconds. A release that does not come up, or falls over in that time, is taken back: the copy of
the database returns, `current` points at the release before, the server starts on it, and the script ends with
an error. A server that was stopped before the update stays stopped. A package the host already runs is not put
on again, unless `--force` says so.

What goes on while the server starts over:

| What | Through the update |
|---|---|
| Interfaces and clients | stay in the kernel, with their handshakes and counters |
| Outbounds | keep their server as a peer, with the handshake and the counters; an outbound through a websocket proxy is carried by the server itself and waits for it |
| Routing rules and firewall tables | stay on the host and are laid anew in one step at start |
| Addresses the resolver put into the sets | are read back from the host at start and laid again with the rules |
| The resolver | answers nothing for the seconds the server takes to start; clients ask again |
| Websocket fronts | keep running: a front is started over only when its files change |
| The panel and the subscriptions | do not answer while the server starts |

### Only the web interface

```
./deploy/publish.sh --ui
scp out/amneziageo-web.tar.gz root@<host>:/root/
ssh root@<host>
tar xzf /root/amneziageo-web.tar.gz -C /root
/root/amneziageo-web/install.sh
```

The server keeps running: the script puts the web interface next to the one the server serves and points
`wwwroot` at it, and the next page opened is the new one. A page already open keeps working, since the files it
may still ask for are copied over from the interface before. The package knows the server it was built for and
refuses a host that runs another one: an interface that asks for what the server does not have yet needs the
whole package. `--force` puts it on anyway. `install.sh --ui` of the whole package puts on its web interface
alone, the same way.

### Going back

```
/opt/amneziageo-server/current/install.sh --rollback
```

points `current` back at the release before and starts the server over on it, with the web interface that came
with that release; the same command again returns to the newer one. Each switch restores the database snapshot
bound to that exact release/build and saves the current database first. If a matching snapshot is unavailable,
the command refuses before stopping the running server. If the target fails to start, the current database and
release are restored. `install.sh --list` shows the retained releases. `amneziageo-server rollback` uses the same
procedure; see [updates.md](updates.md#rollback).

### What the host keeps

| Path | Holds |
|---|---|
| `/opt/amneziageo-server/releases/<release>` | a release of the server and the console |
| `/opt/amneziageo-server/web/<release>` | a release of the web interface |
| `/opt/amneziageo-server/current` | the release that runs |
| `/opt/amneziageo-server/previous` | the release before it, where `--rollback` goes |
| `/opt/amneziageo-server/wwwroot` | the web interface the server serves |
| `/var/lib/amneziageo-server/backup` | database snapshots bound to retained builds and the five newest unbound copies |
| `/var/lib/amneziageo-server/rollback` | bindings from exact release/build identities to database snapshots |
| `/usr/local/bin/amneziageo-server` | the menu of the release that runs |

The host keeps the current release and the one before it, each with its web interface, and the web interface
served before the last one; the rest goes, a release that did not come up among it. `AmneziaGeo.Server.Api` and `AmneziaGeo.Server.Cli`
in `/opt/amneziageo-server` lead to the current release, so the commands above work as they are.

A panel put on before releases kept its files right in `/opt/amneziageo-server`. The first update moves them
into a release of their own, `legacy-<date>`, and goes on from there.

## Moving to another server

The card **Backup** on the **Overview** of the panel downloads a copy of the database and restores the panel from
one. **Download a copy**, for a role with the right to download backups, `backup:read`, saves the database as it is
at that moment: the accounts and tokens, the endpoints with their keys, the clients, the rules and the settings of
the panel. On the new host, as root:

```
amneziageo-server install --restore /root/amneziageo-<name>-<time>.db
```

`install` without the option asks for the file as well. The script checks that the file is a sound database of the
panel, puts the panel on as a package or a container, sets the fresh database aside in
`/var/lib/amneziageo-server/backup` and starts the panel on the backup. On a host that runs the panel already,
`amneziageo-server restore <file>` or **Restore a backup file** in item 5 does the same and sets the database it
replaces aside; a backup of a newer release than the host runs waits until the panel is updated.

**Restore from a file** on the same card puts a backup on the panel that runs, for a role with `access:write`, after a
question: it replaces the accounts and every setting. The page sends the file, up to 1 GiB, as the body of
`POST /api/backup/restore`. The panel checks it as the script does, and checks that it would come up on this host
under the settings of the backup: the addresses it listens on and the certificate with its key. A file it turns down
comes back with 400 and a code:

| Code | The file |
|---|---|
| `backup-empty` | is empty |
| `backup-not-database` | is not a database |
| `backup-foreign` | is a database, but not one of the panel |
| `backup-damaged` | is a database of the panel that is damaged |
| `backup-newer` | comes from a newer release of the panel than the host runs; the panel is updated first |
| `backup-elsewhere` | holds settings the panel would not come up under on this host, an address the host does not carry or a certificate it lacks; `amneziageo-server restore <file>` in the console fits such a backup to the host |

A file over 1 GiB is turned down with 413 and `backup-large`.

A file the panel takes waits beside the database as `restore.db`. The panel writes `backup.restore` into the audit
log of the database it replaces, answers 202 with `{"restarting":true}` and starts over; systemd starts it again, or
compose in a container. Before anything opens the database, the panel moves the database it replaces, with its
journal, into `/var/lib/amneziageo-server/backup/<time>-before-restore` and puts the backup in its place, open to its
owner alone; a backup of an older release is brought up to date as the panel starts. The page waits until the panel
answers again.

The backup keeps the addresses of the old host. The clients reach the server by the name in their configurations,
so the name moves to the new host in DNS and the configurations work on as they are. The certificate of the panel,
the key it signs sign-ins with and the geo files stay out of the backup:

- a certificate the new host lacks comes from Let's Encrypt for the same name when asked, once the name points at
  the new host; otherwise the panel answers without one until item 22 puts it on;
- addresses of the old host the panel listened on drop out;
- the panel downloads the geo sources once it starts.
