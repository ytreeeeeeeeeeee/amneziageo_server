# Outbounds and linked servers

An outbound sends traffic through the host uplink, an existing interface, or an AmneziaWG tunnel.
An AmneziaWG tunnel can connect directly to a linked server or through a WebSocket proxy.
Each outbound has its own mark, and the mark selects the associated routing table.
The linked servers page also shows services paired by invitation. Direct routing remains available in rules.

The panel opens a separate settings page from **Routing → Outbounds**. DNS saved here is the source for rules
that inherit it from this linked server. Use the configuration section to paste an AmneziaWG or WireGuard client
configuration or choose a file. Import fills the endpoint, interface addresses, DNS, keys, MTU, Keepalive and
supported AmneziaWG settings. Review or edit the populated fields before saving.

Select **Import a configuration** for a VPN tunnel. **Create invitation** and **Apply invitation** open
separate forms for service exchange. The starting page determines which role is selected initially.
In **Obfuscation**, the [signature packet profile](configs.md#signature-packet-profiles)
controls `I1` through `I5` for AmneziaWG. Choose **QUIC**, **STUN**, **SIP/UDP** or **DNS** for a
preset, **Custom** to edit the packets or **Do not use** to clear them.
The API returns the `I1` description for `POST /api/outbounds/cps/{profile}`. Use
`quic`, `stun`, `sip` or `dns` for `{profile}`. The request requires `routing:write`.

## Exchange between linked servers

In **Settings → Linked servers**, create an invitation on one server and apply it on the other. Use each
server's HTTPS address, including the panel path when configured. Use the local federation CLI on servers
installed without a panel. Choose the roles and directions for the link. Each direction is relative to the
server where you set it.

| Role | Shared data |
|---|---|
| AmneziaGeo | Active direct VPN endpoints and individually authorized configuration copies |
| Updates | Latest local published client installers by channel, platform and architecture, with version, size and digest |
| Subscriptions | Service availability, HTTPS port when applicable, and explicitly shared subscription copies |
| Proxy server | Enabled local proxy addresses, ports, transports and authentication requirements |

If only one server has the component, create the invitation on that server and select **From us**.
The other server can accept the service in the **To us** direction without installing it. Its
operator manages the service on the providing server. When both sides have the component, select
complementary directions or explicitly agree to **Both directions**. Stopping a service keeps the pairing in
place. Installing another component leaves the original permissions unchanged. Pair again to expand
the agreed directions. Configure an ordinary source by address if you only need to use a service.

The AmneziaGeo role covers configurations. A previous VPN-only link needs a fresh invitation before
it can share profiles. The former standalone configurations role grants no access to profiles.

When you save shared settings or change the profiles selected for distribution, the panel sends a
signed notification to the affected linked servers. It identifies the link and the affected services.
Each recipient checks its permissions and requests fresh data in the background. Saving does not wait
for remote servers. A change to a receiving direction also triggers a local check.
The receiving server checks the link about every 30 seconds and requests a catalog about every five minutes.
This periodic exchange covers missed notifications and links to older versions.
With **From us**, this server answers the recipient's requests. When all services on a link use **From us**,
the panel shows **No recent check** after two minutes without a new check.
With **Both directions**, both servers initiate checks. Each service follows its own direction. An enabled link uses these rules even if it
was set to manual before the upgrade. Disabled links stay disabled. A temporary outage leaves the
last received catalog visible for up to 24 hours. An explicit rejection clears it.

New invitations exchange signing public keys. Each signed catalog message identifies its sender, recipient, link and
revision. The receiver enforces the paired directions and rejects stale revisions. Catalogs carry service metadata. A separate signed exchange carries explicitly granted copies. Configure VPN routes and client subscriptions through their existing settings.

Links created before signed exchange keep their existing roles. To enable exchange, apply a new invitation
using the same panel addresses, roles and directions. Removing a peer revokes its right to exchange data
with this panel. If a database restore rolls back the exchange counters, remove the link from both panels
and pair them with a fresh invitation.

### Client discovery through hello

The authenticated `hello` response includes a versioned `linkedNodes` catalog for the requesting
profile. The issuing server checks the client, VPN interface, traffic allowance, exchange direction,
publication settings and the last successful exchange. Entries expire 24 hours after that exchange.
For a proxy, the destination must match the interface host and port or permit all destinations.

Each catalog carries at most 128 entries identified by server, role and resource ID. Each entry
describes the address, transport, authentication requirement, signing public key and expiry.
A host can advertise multiple roles. The catalog contains no private keys, preshared keys,
passwords or invitation tokens. Separate `linkedProfileAccess` and `linkedVpn` fields carry
profile permissions and backup VPN details for the same revision. Legacy clients can still use
the original service fields.

For each published subscription profile, clients can send the signed pass from `hello` to
`POST /api/federation/public/member/changes` over HTTPS. The linked server compares the profile digest
in `If-None-Match` with its copy and waits up to 25 seconds for a change. It returns a signed notice
when the contents differ, including after a missed update. The client checks the current profile
through `POST /api/federation/public/member/current` with the same pass. Both requests require a valid
grant for that member and client key. When both servers support replica version 4, the issuer signs
a fingerprint of the shared keys and AmneziaWG settings. This lets the client check those settings
before switching to another interface. With version 3, the interface and server key must stay the same.
Disabling **From us** or **Publish to clients** on the issuer stops access once the linked server
receives the change. An expired pass requires a fresh `hello`.

### Check or pause a link

On either server, open the linked server and select **Check** beside **Status**. The panel checks the
link and starts an exchange for the paired services. The overall status shows whether the other panel
answered. Each service shows its last successful synchronization and any current error. On the receiving
side, check the subscription and configuration counts to see how many copies arrived. Receiving a
catalog alone confirms only the service details.

Open the server from **Subscriptions** to see synchronization for that server's subscriptions.
In **Synchronization**, use **To us** to receive data and **From us** to send it. Select **Save**.
Each direction agreed during pairing starts on. Other directions stay off and cannot be selected.
Turning off both directions pauses this service. Other services on the link keep their own settings.
When all services are off, scheduled checks stop. Links paused before an upgrade stay paused.
The panel checks reachability with a signed HTTPS request. **Server available** means that the
peer answered that check. The result of each service exchange is displayed separately.
**Server unreachable** reports a failed check. **Link disabled on this server** and
**Link disabled on the other server** identify where the exchange was paused.
**Link removed on the other server** indicates a revocation that requires a new invitation.

### Remove a link

Either panel can remove the link from the linked server details. Select **Remove link** and confirm.
The operation applies to every role in the pair. It revokes access locally while the peer is offline,
and the peer learns about the revocation on its next check. Installed services and original profiles remain.

On a standalone server, use `federation check <peer-id>`, `federation disable <peer-id>`,
`federation enable <peer-id>` or `federation remove <peer-id>`.

### Set access and behavior

Open **Access** on the linked server. The available settings depend on the service and the directions
agreed during pairing.

| Setting | Effect |
|---|---|
| Publish to clients | Makes the service available to clients through the outgoing catalog. |
| Trust mode | **Partial** shares only selected public details. **Full** permits full copies when both servers agree and the issuer selects the profiles. |
| Allow recovery | Enables individual approvals for received full copies. Starts disabled. |

The receiving server stores the catalog and any authorized copies for the role automatically.
Only clients with access to a copy can retrieve it. Turning off **To us** also stops serving received
copies and disables recovery for the service. Turning off **From us** pauses publication to clients.
When you resume sending, the service uses its previous **Publish to clients** setting.

**Subscriptions** and **AmneziaGeo** support copies when the role was negotiated with the component
installed on both servers. Switching to **Partial** on the receiver stops its full downloads and recovery
immediately. Switching to **Partial** on the issuer retires its full grants. The receiver applies the revocation
at the next successful exchange or when the snapshot expires.

When upgrading a link that used the legacy trust flag, the servers keep public access within the
negotiated roles. The upgrade clears full grants, cached full copies and pending recovery codes
for that legacy link. Original profiles remain with the issuer. Choose **Full** on both
servers and select the profiles again to share full copies.

Administrators need both `access:write` and `routing:write` to list links or start an exchange using
`GET /api/federation/peers` and `POST /api/federation/peers/{serverId}/check`. The same scopes apply
to `PUT /api/federation/peers/{serverId}/policy`. Changes to trust mode, client publication or copy permissions require
`clients:write` and HTTPS.

The standalone **Updates** and **Subscriptions** services expose the same settings
through their local CLI. Read the current policy with `federation policy <peer-id>`.
Change one permission with `federation policy <peer-id> <role> <setting> <on|off>`. The paired roles
are `amnezia`, `updates`, `subscriptions` and `proxy`. Use `receive` for **To us** and `send` for **From us**.
The earlier name `send-catalog` also works. The other settings are `publish-to-clients`, `own` and
`allow-recovery`. Use `own on` for **Full** trust mode and `own off` for **Partial**.
Only permissions available for the local component and the agreed direction can change.

## Exchange catalogs from standalone update servers

An independently installed [client updates server](install.md#the-client-updates-server-alone) can pair
with another updates server or a panel for the **Updates** role. Give each side the HTTPS root of its
listener, for example `https://updates.example.net:8445/`. Use the panel path when addressing a panel
with a configured path. The update server's catalog exchange uses the listener root regardless of its
client download path. Each end must trust the CA that signed the other server's TLS certificate.
The exchange also verifies signatures against the public keys saved when pairing.

Define this shell function on a native installation to run the local CLI with the service settings.

~~~bash
federation() {
  sudo systemd-run --quiet --wait --pipe --collect \
    --property=EnvironmentFile=-/etc/amneziageo-updates/updates.env \
    --working-directory=/opt/amneziageo-updates/current \
    -- /opt/amneziageo-updates/current/AmneziaGeo.Server.Updates.Host federation "$@"
}
~~~

For a Docker installation, run the CLI in the existing container.

~~~bash
federation() {
  sudo docker exec amneziageo-updates \
    /opt/amneziageo-updates/AmneziaGeo.Server.Updates.Host federation "$@"
}
~~~

On the recipient, create an invitation for the **To us** direction.

~~~bash
umask 077
federation invite https://mirror.example.net:8445/ receive > invitation.txt
~~~

Transfer the invitation privately to the publisher within 15 minutes. The path passed to the CLI must
be visible to its process. For Docker, use a private file in the mounted
`/etc/amneziageo-updates` directory. On the publisher, inspect and apply the invitation with **From us**.

~~~bash
federation inspect /etc/amneziageo-updates/invitation.txt
federation pair https://publisher.example.net:8445/ send /etc/amneziageo-updates/invitation.txt
~~~

Use `both` on both servers for bidirectional exchange. Start a check with
`federation check <peer-id>`, using the `serverId` reported by `federation list` on that host.
For a panel peer, use **Check** in **Linked servers**. Receiving update servers also check linked
catalogs about every five minutes.

On a receiving server, `federation list` and `federation refresh` report the incoming catalog and
`updateComparison`. Each entry compares a release with its local counterpart in the same channel,
platform, architecture and variant. The status shows whether the local release is missing, the remote
release is newer, the versions and file metadata match, the remote release is older, or the same
version has conflicting file metadata. Each catalog considers the eight newest local release tags per
channel and advertises up to 24 installers total. An advertised installer is the latest candidate for
its combination. Each server continues serving its own release files.

### Synchronize client installers

In **Updates**, select **Sync now** to check linked servers that allow catalog reception and
public GitHub repositories added under **Release synchronization**. The standalone update server
provides the same controls after token login. Configure the source where the files are stored.

* **Add source** accepts an HTTPS repository link such as
  [bor-project/amneziageo](https://github.com/bor-project/amneziageo). Choose Stable, Beta, or both.
  Up to eight repositories can be configured. Add only publishers you trust.
* **Add default** adds the official client repository, enables Stable and automatic downloads,
  and makes the local panel's store the default update server for clients. It keeps existing
  local paths, ports, credentials, repositories and additional client addresses. When switching
  from an external service, the panel generates a separate local path and token.
  A standalone server keeps its own listener and credentials.
* **Restore previous settings** returns to the server and sources saved before the first
  application of the defaults. Repeating the action to add defaults keeps this snapshot.
  Restoring leaves the downloaded files in their storage directory.
* Automatic downloads start off. Enabling them starts a check. GitHub catalogs refresh hourly,
  including on servers without links. A manual check refreshes immediately. Scheduled checks
  of linked servers continue on their own schedule.

The server checks GitHub's release metadata over HTTPS, verifies the SHA-256 digest of
`update.json`, and compares installer sizes and digests against both the manifest and the API.
These checks rely on the repository owner's control of releases. They do not establish an
independent publisher signature. Clients receive the local release URLs. GitHub credentials
are not accepted. See [private repository access options (Russian)](ru/github-private-releases.md).

In the panel, use `/api/client-updates/sync` with the `client-updates:write` permission.
On the standalone server, use `/sync` under `Updates__Path` with the server's own bearer token.
Use `GET` for status and `POST` for a single run. Use `PUT` to set `automatic` and optionally
replace the `github` list. Append `/defaults` or `/restore` to the sync URL and send a `POST`
to apply the default source settings or restore the previous settings.

The standalone server also provides these commands.

~~~bash
federation releases status
federation releases sync
federation releases auto
federation releases manual
~~~

The last two commands enable or disable automatic downloads for the local release directory.
The sync command reports the number of files downloaded or skipped and lists conflicts and failed files.
An automatic run writes its result to the service journal.

For each channel, platform, architecture and variant, the receiver selects the highest version in
the signed peer catalogs and verified GitHub manifests. It skips newer or identical local copies.
Conflicting sizes or SHA-256 digests for the same installer block that release.
Manual and scheduled runs share the same download lock.
The server can try another mirror with matching metadata if a transfer fails.

A public installer URL receives an anonymous HTTPS request. Other transfers use a signed request
on the paired link. The receiver checks the file size, SHA-256 and installer format before making the
release available. It keeps serving the previous release during a transfer. This copies client
installers only. It leaves the panel version and the clients' installation settings unchanged.

Use `federation remove <peer-id>` to remove a link. The server retains its signing identity,
peers and recently received catalogs in the private `federation` subdirectory of its data directory
(`/var/lib/amneziageo-updates` by default). A read-only release store continues serving files if federation state is unavailable.
To enable the exchange with a read-only release store, set
`Federation__StateDirectory` to a separate writable directory inside the service's persistent storage.
Include the federation subdirectory in backups that preserve the linkage.
Define `Federation__AllowedPrivateAddresses__0` and subsequent entries in
`/etc/amneziageo-updates/updates.env` for explicitly trusted private peer addresses. Apply the
edited environment by restarting the package service or recreating its container.

## Replicate subscriptions and configurations

On the issuing panel, open a linked server with **Subscriptions** or **AmneziaGeo** set to **From us**
or **Both directions**. Select individual profiles or a subscription containing multiple profiles. Group grants
follow the source subscription as profiles are added or removed. Each role supports up to 16 grants
across both views. A shared subscription can contain up to 64 profiles, subject to the exchange size limit.

| View | Permission | Contents |
|---|---|---|
| Public details | Explicit selection on a paired link | Client and server public keys, assigned addresses, endpoint, allowed IP ranges, IP addresses of DNS servers, MTU and keepalive. |
| Full copy | **Full** on both ends for the role and explicit selection | Original configuration with its client private key and connection credentials. |

A public grant remains public if you select **Full** later. To send a full copy, select the publication
separately. Switching to **Partial** retires full grants for the role and preserves its public grants. A receiving
server stores and serves each authorized view automatically.

An administrator needs `access:write`, `routing:write` and `clients:write`. Saving a grant over HTTPS
displays its mirror link once. Keep both types of mirror links private and omit the federation subscription
and configuration paths from reverse proxy access logs.

Use **Check** or wait for the next scheduled exchange. Public links under
`api/federation/public/subscriptions/{token}` and `api/federation/public/configs/{token}` return JSON
metadata. Public data contains no private keys, preshared keys, proxy credentials, or original subscription
tokens. A public link cannot be used to import a VPN profile or recover a key. Both servers must support
replica protocol v3 or v4 to exchange public details. Append `/{memberId}` to a public subscription
URL for the public fields of one member. The member ID stays the same when profiles change order.
The response ETag changes with the selected public data. A missing or revoked member returns HTTP 404.

Full subscription links use `api/federation/subscriptions/{token}`. The related direct URL for
a grouped member is `api/federation/configs/{token}/{memberId}`. A single-profile grant has the direct URL
`api/federation/configs/{token}`. The **AmneziaGeo** role grants direct downloads only. Full copies require a signed
exchange with explicit confirmation of ownership from the recipient. Older peers without this
confirmation cannot receive private values.

On standalone subscription servers, use the local CLI with the service settings and an
existing publication ID file. `grant-public` and `revoke-public` manage public detail copies.
`grant` and `revoke` manage full copies.

~~~bash
federation grant-public <peer-id> <publication-id-file>
federation revoke-public <peer-id> <publication-id-file>
~~~

The receiver checks role and direction independently for each link and stores complete valid snapshots.
Copies remain available for up to 24 hours since the last accepted snapshot. Removing a grant or rotating
the original subscription token removes the copy at the next successful exchange. Removing the link on
the receiving side stops delivery there. A former recipient may retain a disclosed client key. Rotate that
key to revoke its VPN access.

Received copies cannot be granted onward. Update, proxy and previous VPN-only links do not exchange subscriptions or
configuration exports. To import a subscription on a new device, supply its original URL or an authorized
full subscription mirror URL. The client can automatically refresh existing profiles from approved public
mirrors while retaining local keys. To recover one profile, see [device recovery](#recover-a-configuration-on-a-replacement-device).

## Prepare a backup VPN node for a client

1. On the primary server A, open **Clients**, edit the client and copy its **Public key**.
2. On the backup server B, add a client on an active interface. Enter that public key and choose an unused
   tunnel address on B. Leave the key field blank only when creating an unrelated client with a new key pair.
3. Link the two servers with **AmneziaGeo** installed on both. B must send its catalog to A.
   On B enable **From us** and **Publish to clients**, then select the new client under **Public configuration details**.
   On A choose **To us** when pairing with B.
4. On A select **Check** and refresh the client's hello on A before testing a primary outage.

The client receives a signed public profile for B in the encrypted hello from A. Only an enabled peer with
the same client public key, a matching interface and a current grant qualifies. The client keeps its private
key locally. When connecting to B it proves that key again and requests B's current transport settings
over a separate encrypted hello. The public copy contains neither the preshared key nor the header key.

B must accept HTTPS on the TCP port matching its UDP endpoint and present a certificate trusted by
the client for that hostname. When the services port differs, the compatibility listener still needs
that TCP port free. A private UDP endpoint, a stopped interface, an expired copy or a revoked grant
prevents new connections through this mechanism. A disconnected primary can be unavailable for the
remaining lifetime of the signed profile, up to 24 hours. Removing the public grant on B stops new
transport requests. Disable the peer on B as well to withdraw VPN access from an already configured device.

## Recover a configuration on a replacement device

A server in **Full** trust mode can restore an authorized full copy while the issuer is unavailable.
On the server holding the copy, open the linked server for the issuer. Enable **Allow recovery** for its
incoming **Subscriptions** or **AmneziaGeo** role. An authorized administrator selects one cached
member, including when the mirror holds a subscription with several configurations.

1. Open the **Page to open on the new device** over HTTPS. Copy its device request and keep that tab open.
2. On the receiving server, open **Recover a configuration**. Verify the owner's identity and confirm that
   the request came from their replacement device. Select the profile and approve the device request.
3. Give the owner the one-time code. The owner enters it in the tab that generated the request and
   imports the returned `vpn://` configuration into the VPN application.

Approval requires `access:write`, `routing:write` and `clients:write` on the receiving panel. The code
expires after ten minutes, binds to the request and exact profile revision, and can be redeemed once.
The receiving server also checks its current federation policy and the lifetime of the full copy,
up to 24 hours since the last accepted snapshot. Changing the link policy, revoking the link, or
replacing or withdrawing the selected revision invalidates the approval. Public copies are unavailable
for recovery. Existing full-copy URLs continue working under their existing access rules.

On a standalone subscription server, open `/api/federation/recovery` on the HTTPS
listener root and use its local CLI. The approval takes the `replicaId`, `memberId` and
`revision` from the listing. For an older singleton copy with an empty `memberId`, use `single`.

~~~bash
federation policy <peer-id> subscriptions allow-recovery on
federation recovery-list <peer-id>
federation recovery-approve <peer-id> <replica-id> <member-id|single> <revision> <device-request>
~~~

Restoration returns the original endpoint and keys. The configured VPN endpoint must be reachable for
the restored profile to connect. Retire the copy on the replaced device before using the same profile
on its replacement. Register a separate profile for an additional device.

## IPv4 and IPv6 transport

For a direct tunnel to a linked server, enter a DNS name under **Address** and expose the same UDP **Port** on
the addresses published in its `A` and `AAAA` records. The panel prefers a routable IPv4 address on the first
attempt. If the tunnel stops answering, it resolves the name again and tries the next routable address. It
keeps using an address that answers.

For a linked server used through **WebSocket**, publish the `A` and `AAAA` records for the proxy's public host.
If the carrier fails, it can try another address of that host using the configured proxy port, path, TLS name and
certificate settings.

A literal IP in **Address** selects that one destination address. Enter an IPv6 literal such as `2001:db8::10`
without brackets in the panel, with the port in its own field. In a client configuration use
`Endpoint = [2001:db8::10]:51820`. **Interface address** and **Server DNS** apply to traffic inside the tunnel.

## Rights

| Route | Right |
|---|---|
| `GET /api/outbounds` | `state:read` |
| `GET /api/outbounds/{id}` | `state:read` |
| `GET /api/outbounds/draft` | `routing:write` |
| `POST /api/outbounds/awg/keys` | `routing:write` |
| `POST /api/outbounds/awg/import` | `routing:write` |
| `POST /api/outbounds/cps/{profile}` | `routing:write` |
| `POST /api/outbounds` | `routing:write` |
| `PUT /api/outbounds/{id}` | `routing:write` |
| `POST /api/outbounds/{id}/switch` | `routing:write` |
| `POST /api/outbounds/{id}/move` | `routing:write` |
| `POST /api/outbounds/{id}/apply` | `routing:write` |
| `POST /api/outbounds/{id}/probe` | `routing:write` |
| `POST /api/outbounds/apply` | `routing:write` |
| `DELETE /api/outbounds/{id}` | `routing:write` |

`routing:write` is the same right the geo databases are managed under, and it counts as sensitive: a
caller without a fresh login is refused. Keys are answered only to a caller that holds it.

## The kinds

| Kind | Carries |
|---|---|
| `local` | the uplink of the host, no interface of its own |
| `interface` | an existing interface, with explicitly selected IPv4/IPv6 support and optional gateways |
| `wg` | an AmneziaWG interface the host raises as a client of another server |
| `ws` | the same interface, with its UDP carried inside a websocket to a wstunnel proxy |

Choose Direct in a routing rule to use the host route. The outbound list also shows local paths, including
paths used by existing rules and balancers, and lets you manage their settings.

## Through an existing interface

Choose **Existing interface** in the channel form, or send `kind: "interface"` to the ordinary
outbound routes. The logical outbound name can differ from `interfaceName`. Both `ipv4` and `ipv6`
must be present in a request, and at least one must be true. `gateway4` and `gateway6` are optional;
an empty gateway installs a default route directly through the device. A gateway must be a unicast
address of an enabled family. Gateways are normalized before storage and application; for example,
`[fe80::1]` becomes `fe80::1`. Zone suffixes such as `%2` or `%eth0` are rejected: select the
device through `interfaceName` and enter the gateway address without a zone. Invalid addresses are
rejected. DNS and probe addresses must also belong to an enabled family.

```json
{
  "kind": "interface",
  "name": "ams-interface",
  "interfaceName": "tt-ams",
  "ipv4": true,
  "ipv6": false,
  "gateway4": "",
  "gateway6": "",
  "isEnabled": true,
  "closePrivate": true,
  "dns": ["1.1.1.1"],
  "probe": "1.1.1.1",
  "probeEvery": 30
}
```

The device must already exist and be up. The driver never creates, removes or reconfigures it:
addresses, MTU and existing routes outside the outbound's allocated table remain unchanged.
It reconciles only its own routing table and policy rules. Disabling or deleting the outbound
removes those entries while preserving the device. A missing or down device makes the outbound
unavailable; the background watch retries when it returns.
Switching between a managed AWG outbound and this type on the same device is refused before the
API saves the change: withdrawing the managed type would otherwise delete the device being reused.
Select a different device for such a type change.
An interface referenced by a managed outbound remains reserved in the database even when that outbound
is disabled: its later cleanup or startup must not delete a device reused by an external outbound.

Unsupported families get an unreachable default route, so marked packets cannot fall through to
the host's main table. Routing rules, priority/round/sticky balancers, the route tester and DNS
upstream selection use only members supporting the packet or name server's address family.
If none supports the family, traffic is held rather than sent through another route.

For externally managed interfaces, NAT, TCP MSS and private-network restrictions match the outbound
mark as well as the device. Two such outbounds can share a device with different private-network
settings. These entries do not install the AWG-wide ingress drop rules on an existing interface.
Its other firewall policies remain the responsibility of the interface's existing configuration.

Settings are stored in the separate `InterfaceOutbounds` table and are included in ordinary database
backups. It contains the device name, supported families and optional gateways, linked to the common
outbound row. Probing uses the common `probe` setting.
Downgrade is refused while interface rows exist, preventing unsupported base rows or data loss.

## Through a websocket

A `ws` outbound is for a network that carries web traffic and nothing else. The panel binds a loopback
port, points the interface at it, and every datagram travels to the proxy as one websocket message; the
proxy hands it to the server on its own loopback, at the port the outbound names. The websocket opens on
the first datagram and is opened again after a drop.

| Setting | Holds |
|---|---|
| Websocket proxy | the proxy, as `proxy.example.net` or `wss://user:secret@proxy.example.net:8443/token` |
| Address, Port | the server behind the proxy, and the port the proxy hands the tunnel to |

A bare name takes the port of the server; an address carries the port, the path token and the basic-auth
credentials. Changing the proxy opens a new carrier and drops the old one; turning the outbound off takes
the carrier down. Every other setting is the one a `wg` outbound carries.

Another AmneziaGeo server takes the websocket on the port of the services of its endpoint, under the path of that
endpoint, and only with the token of the keys, see [services.md](services.md). A proxy that names no credentials
gets that token, counted from the private key of the outbound and the public key of the server, and then takes
whatever certificate the front presents; such a proxy is named as `wss://<host>:<port of the services>/<path>`, and
without a path it comes under `v1`, the path of the endpoints of the releases before.

## The settings of a tunnel

| Setting | Holds |
|---|---|
| Name | the name of the interface, up to 15 characters |
| Address, Port | where the server is reached |
| Interface address | the ranges the interface carries, as the server handed them out |
| Server DNS | the default resolvers reachable through this connection, including those read from an imported configuration |
| MTU, Keepalive | the packet size and how often the path is held open |
| Close private networks | whether a client is kept out of the private ranges behind the tunnel, on for a new tunnel |
| Private key | the key of the interface; the public one is derived from it |
| Server public key | the key the server is known by |
| Preshared key | the key added on top of the handshake, when the server asks for one |
| Obfuscation | the AmneziaWG shape, which has to match the server exactly |

A tunnel with no obfuscation at all is a plain WireGuard tunnel, and nothing is sent to the kernel about
it. A tunnel that carries some of it is checked the way an endpoint is. The linked server uses the same
[signature packet profiles](configs.md#signature-packet-profiles) in its **Obfuscation** section.

## The probe

Every outbound carries a probe of its own: the name server it asks over UDP, and how often. The question
goes out under the mark of the outbound, so it takes the way out the rules take, and an answer means that
way is open. The panel asks for `example.com` and waits two seconds.

| Setting | Holds |
|---|---|
| Name server | the server the probe asks, empty for no probe |
| Every, seconds | how often the probe goes out, from 5 to 3600 |

Two probes that miss in a row take the outbound off the balancers, and one answer brings it back. A probe
that cannot be marked, which is what happens without `CAP_NET_ADMIN`, leaves the verdict as it was, and the
age of the handshake stands in again.

`POST /api/outbounds/{id}/probe` sends one probe at once and answers with what the host holds for the
outbound. The panel does the same under `Probe now` in the row menu.

## Reading a client configuration

`POST /api/outbounds/awg/import` takes the `.conf` an AmneziaWG server hands its clients and answers with the
outbound it carries: keys, address, obfuscation and endpoint. Nothing is stored: the answer is a draft the
panel fills the form with. In the panel the same thing is the field at the bottom of the form.

## The mark, the table and the rule

Every outbound is given the first free mark from `0xA601` up, and a routing table of its own from `42601`
up. A `local` outbound looks the way out up in the main table instead. What lands on the host is:

- `ip rule add pref 10000+n fwmark <mark> lookup <table>`, above the main rule, so an unmarked packet
  keeps going the way it went before;
- `ip rule add pref 10255 fwmark 0xa600/0xffffff00 unreachable`, in both families, right below the rules of
  the outbounds, so a marked packet whose outbound is off, gone or without an interface is refused instead of
  falling through to the main table and leaving through the uplink;
- `default dev <name> table <table>` for a tunnel;
- one firewall table, `inet amneziageo_out`, that masquerades what leaves through every outbound that is
  on, holds a TCP segment down to what the path carries and filters what comes out of the tunnels.

The refusal covers the traffic of the rules, the probe, the resolver and every other socket under a mark:
while the interface of a tunnel is down, its table is empty and its probe misses, so the outbound stops
carrying traffic, a rule that holds keeps its traffic and a balancer moves to another member. A client whose
connection broke this way gets `network unreachable`, and a packet of a connection the host no longer tracks
is dropped rather than sent on under the address of the client, see [rules.md](rules.md).

Policy rules are checked separately for IPv4 and IPv6, including the table, action and full mark mask.
A rule at the outbound's priority with its mark but different settings is removed before the correct one
is installed. A failed removal or installation is reported and the next attempt checks both families again.

A network manager that starts over drops the rules it did not lay itself: systemd-networkd does, under
`ManageForeignRoutingPolicyRules=yes`, its default, whenever it is restarted. The watch that probes the
outbounds looks at both rules whenever the kernel tells of a change of the routing rules or the interfaces of the
host, and every five seconds when the panel does not hear the kernel, lays again the ones the panel had laid and
the host lost, and writes `the rule of '<name>' was gone and is laid again` to the log.

The interface itself is given no mark: the mark is what sends a packet into the tunnel, not what the
tunnel puts on its own packets, so there is no loop to break. The interface takes each of its addresses
alone, as `/32` or `/128`, whatever mask the server handed it with, so the network behind the tunnel is
reached through the rules and never through a route of the main table.

## What a tunnel lets back

The server at the other end of a tunnel is trusted with what the host sends into it and with nothing
else. Out of a tunnel the host takes only what answers a connection it made or passed on: a new
connection that comes out of a tunnel is dropped, both on its way to the host and on its way through it.
Nor does the host pass on what came in on the uplink and would leave through it again, so the
masquerading of a `local` outbound covers the clients and the host alone.

```
chain input {
    type filter hook input priority filter; policy accept;
    iifname { "awgbor" } ct state established,related accept
    iifname { "awgbor" } drop
}
```

A tunnel with **Close private networks** on also rejects a new connection a client opens through it to
a private range: `10.0.0.0/8`, `100.64.0.0/10`, `169.254.0.0/16`, `172.16.0.0/12`, `192.168.0.0/16`,
`fc00::/7` and `fe80::/10`, which is where the tunnel network of the server and whatever stands behind it
live. With it off, a rule that sends such a range into the tunnel takes the client there, under the
address of the tunnel.

## Putting it on the host

`OutboundConfig` is the abstract contract for identity, routing, DNS and probe settings.
`Name` is the identity used by rules, balancers and the resolver. `InterfaceName` is the network device
used by the shared firewall, or an empty string for the host's uplink; `UsesInterface` is derived from it.
AWG explicitly keeps `InterfaceName == Name`, preserving its existing settings and database format.
Another implementation can name its outbound `exit-ams` and use `tt-ams` without changing AWG or adding
an interface field to the common API. `OwnsInterface` declares whether the driver creates and removes the
device: AWG owns its interfaces, while an external-interface implementation does not. Two external outbounds
may share a device; a device held by an owning driver cannot be taken over by another outbound.
Interface cleanup remains the driver's responsibility;
this contract alone does not register an existing interface as an outbound.
`LocalOutboundConfig` describes the way out through the host itself; `AwgOutboundConfig` derives from the same contract and adds the server, keys, interface addresses, MTU, keepalive, obfuscation and websocket proxy.
`InterfaceOutboundConfig` carries the device, supported families and optional gateways. Existing AWG
and local configurations retain their previous family behavior and wire format.
`OutboundEntity`, `OutboundRequest`, `OutboundResponse` and `OutboundState` contain only common fields.
Their AWG counterparts own the protocol fields, including the peer endpoint and handshake diagnostics.
The common configuration, entity, request and response types are abstract. Local outbounds have their own
`LocalOutboundConfig`, `LocalOutboundEntity`, `LocalOutboundRequest`, `LocalOutboundResponse` and state types.
All outbound entities are declared in `Entities.cs`.

EF uses TPT inheritance: `Outbounds` stores common settings, `LocalOutbounds` identifies local rows,
and `AwgOutbounds` stores keys and tunnel settings. The local migration creates the matching derived rows
for existing local outbounds without changing their identity or settings.
Interface outbounds store their device and gateway settings in `InterfaceOutbounds`.
The migration copies existing `wg` and `ws` rows before removing their protocol columns from `Outbounds`;
the isolated downgrade of that migration restores these columns and their contents. To revert an upgrade
that also applied the routing-table migrations, restore the pre-upgrade database backup.

JSON requests use `kind` (`local`, `interface`, `wg`, `ws`) to select the request subtype. A local request and response
have no server, key, obfuscation or handshake fields; sending protocol fields in a local request is refused.
AWG and WS retain these fields in their own response subtype. Lists can contain all subtypes; key visibility
still follows the caller's permissions. Key generation and config import use `/api/outbounds/awg/keys` and
`/api/outbounds/awg/import`. A draft without a requested kind now starts as `local`.

Persistence and response factories are registered alongside the implementations. The shared store,
rules, firewall, resolver and probes use the common contracts and the `UsesInterface` capability.

`OutboundHost` selects an `IOutboundDriver` by kind. `AwgOutboundDriver` prepares, restores and removes
the interfaces and routes of both `wg` and `ws` outbounds and reads their handshakes and counters;
`LocalOutboundDriver` uses the main routing table without creating an interface. The host keeps policy
rules, the refusal rule and the firewall shared, and combines each driver's state with the verdict from
`ProbeLive`. `ProbeRunner` and `IProbeLink` probe every kind under its outbound mark independently of the
driver. Drivers are registered in `OutboundServices`; adding a kind also requires its settings to be
accepted by outbound validation and represented in the API and panel.

Probe readings are cached by outbound ID and belong to the saved configuration revision, kind, interface,
mark, table and probe server they checked. Renaming an outbound or assigning its former name to another
outbound cannot mix their readings. Disabling a probe immediately stops using its previous verdict. A changed
revision starts a fresh failure count, and a late answer from an older revision cannot replace the newer verdict.

The database holds the desired configuration. The host separately records the resources it may hold and
the outcome of the last operation for each outbound ID and mark. A failed initial Apply, reconfiguration,
switch-off or interrupted operation stays unavailable until Apply or the background watch completes it.
A saved revision is not reported as applied merely because an older revision still has a live interface.
Cleanup is retried even after the database row is removed, and a second edit also cleans a partially applied
replacement. Firewall protection for retained resources remains until cleanup succeeds, even when the
desired outbound is disabled or removed. Names, marks and managed interfaces remain reserved by their
resource owner during cleanup; API create and edit requests that conflict are refused before writing the
database. Host operations also check ownership, so an unapplied conflicting configuration cannot delete
another outbound's interface. This resource ownership is kept in memory: a process
crash can leave an unused old interface to be removed separately, while startup still reconciles policy
rules against the saved configuration.

Adding, changing, turning on and off, and removing an outbound each put it on the host straight away.
Renaming a linked server updates processing rules, balancer memberships and migrated member-DNS overrides that
reference it. A referenced connection is not removed: the response is `outbound-in-use`. The settings and deletion
page link to its rules and balancers. Rules select their processing object on their own page; the Use section here
shows those references without independently retargeting them. Balancer memberships may still be edited here.
DNS inheritance reads this connection's current saved DNS rather than an independent resolver-exit policy.
`POST /api/outbounds/apply` goes over every outbound, rewrites the firewall table and lays the rules again;
the panel does the same when it starts, so the outbounds and the rules come back after a reboot. An interface
that already carries the server of its outbound and no other peer keeps it, with the handshake and the
counters, so the panel starting over does not break the tunnel. An interface that carries another obfuscation
is laid anew instead, with the keys, the server and the addresses of the outbound: the kernel takes no field of
the obfuscation away and refuses some changes of it in place, so moving an outbound to a server with another
profile would leave the interface half old. An outbound that is turned off is taken off the host: the rule
goes, the table is cleared, and the interface is removed.

The panel checks enabled outbounds a quarter of a second after a kernel notification about an interface, route
or policy rule, and every five seconds without a notification. If an AWG or WebSocket tunnel interface is
up, the check restores one default route through the tunnel per IP family. It removes competing defaults and
keeps more specific routes in the table. A down interface is brought up
with its addresses and routes. A missing interface is recreated with its keys, addresses, routes and, for a
`ws` outbound, its carrier. The outbound carries nothing until the check runs. An interface
the host refuses is tried again once a minute, or at once when the outbounds change. A change of
the outbounds through the panel and this round take turns, so an outbound that was just turned off is not laid
again behind the change.

Raising an interface, writing keys to it and changing routing rules need `CAP_NET_ADMIN`. Interface
errors are reported in the outbound's `fault`. If `nftables` refuses the shared outbound firewall or the
routing rules, the affected outbound mutation or apply request returns `409 host-refused`. A committed
create, edit, switch or removal includes the outbound ID in `savedId`. A manual apply reports `savedId: null`.
The panel refreshes the affected lists after a conflict and shows when the database change was saved.

Enabled outbounds stop being eligible for routing while the shared outbound firewall is pending. The
background check retries the routing rules independently of that firewall and any database changes. Setting
`Routing:Sudo` to true runs `ip` and `nft` through `sudo -n`.

## What the panel shows

Open **Routing → Outbounds**. Import a client configuration with **Read** to fill the
editor, or **Apply** to save the pasted configuration immediately. The editor includes the
address, port, keys, DNS, obfuscation and reachability check. Save keeps the editor open.
Use Close or the breadcrumbs to return.

### Connection discovery

**Check now** in Connections probes the active link and refreshes the authenticated
hello catalogue. An enabled linked server refreshes automatically at the interval configured
under **Settings → Subscriptions**, 15 minutes by default (0 disables periodic updates).
Successful refreshes replace the advertised list, including removals. Failed refreshes
retain the preceding list. The UI shows each advertised transport, public host, port, path
and reachability when known.

Select the primary connection or an offered proxy in a routing rule or at the balancer
member. WebSocket is supported for the advertised proxy path in this version. A removed
or incompatible offer cannot carry traffic. The server holds the rule rather than falling
back directly. A WireGuard/AmneziaWG peer has one active connection path. Use different
client profiles when independent paths must run at the same time.

The Connections section requires a saved linked server. The endpoint
`POST /api/outbounds/{id}/probe` requires `routing:write`. The read response returns
`discovery` with availability metadata, without proxy credentials.
