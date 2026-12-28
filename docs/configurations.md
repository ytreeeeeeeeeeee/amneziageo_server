# Legacy configuration delivery

The legacy configuration server serves published VPN profiles over HTTPS from its own SQLite database. The operator
creates or exports profiles in the panel, prepares a publication, and imports it with the local command. The
server stores each accepted version and reads the latest one on each request. It can run independently of the
VPN, panel, subscriptions server, and updates server.

For new installations, select [Subscriptions](install.md#install-standalone-components). AmneziaGeo
creates VPN profiles. The subscriptions service delivers groups and individual profiles. Existing
`amneziageo-configs` installations keep their service name, HTTPS listener, original files and URLs.
To update one, select `role=components`, `components=configs` and the existing package or Docker mode.
Use the release channel containing the compatibility update. This operation does not install a VPN.
If both listeners exist, update the legacy listener separately.

## Build and run

Build the package from a source checkout with .NET 10.

```bash
staging=$(mktemp -d)
bash deploy/publish.sh --configs "$staging/amneziageo-configs"
```

Extract the resulting tarball into the deployment directory. Run the self-contained executable as the account
that owns the configuration data. Set absolute PEM paths for a certificate chain and its private key. The
certificate must cover the hostname clients use.

```bash
export Configs__Directory=/srv/amneziageo-configs
export Configs__Certificate=/etc/ssl/configs/fullchain.pem
export Configs__CertificateKey=/etc/ssl/configs/privkey.pem
./AmneziaGeo.Server.Configs.Host
```

| Environment setting | Default and purpose |
|---|---|
| `Configs__Directory` | `/var/lib/amneziageo-configs`, the directory holding `configs.db` |
| `Configs__Listen__0` | `127.0.0.1`, the first IP address to bind. Set `Configs__Listen__1` and subsequent entries for more addresses |
| `Configs__Port` | `2097`, the HTTPS port |
| `Configs__Path` | `sub`, the path prefix |
| `Configs__Domains__0` | Optional first accepted HTTP host. An empty list accepts any host. Local loopback checks also work with other hostnames |
| `Configs__Certificate` | Absolute PEM path to the TLS certificate chain |
| `Configs__CertificateKey` | Absolute PEM path to the TLS private key |
| `Configs__IsEnabled` | Set to `false` to suspend profile delivery |

`GET /health` returns HTTP 204 over TLS. For remote clients, bind a reachable IP address.

## Publish and read profiles

Run the executable and its local commands with the same account and `Configs__Directory`. Restrict access to
the directory, database, backups, and import and export files. Publication files contain access secrets and
VPN profile private keys.

```bash
./AmneziaGeo.Server.Configs.Host publish /path/to/private/publication.json
```

Use format-1 JSON with one complete snapshot per access group. Keep each profile's positive `memberId` stable
and use the corresponding exported `.conf` text and `vpn://` link. Use a generated secret for the case-sensitive group URL `id`.
Include the public keys and usage snapshot when preparing the same publication for a subscription. The JSON
fields and an example are in [Publish a version locally](subscriptions.md#publish-a-version-locally).

A higher `version` replaces the group's current snapshot in one transaction. Repeating the current version
with identical content succeeds. The store rejects older versions and different content for a version already
served. To revoke access, publish a higher version with `"isEnabled": false` and empty `configs` and
`publicKeys`. A higher enabled version restores the profiles at their existing URLs. Revocation takes effect
on subsequent HTTP requests.

Read a profile with `GET /<prefix>/<id>/<memberId>`. The public URL has the same structure as an individual
configuration URL in the panel's `hello` response. Only the matching member of an enabled group is served.
Unknown secrets, missing members, and revoked groups return HTTP 404. Treat the full URL as a credential.

A successful response contains the original `vpn://` link as plain text with `Cache-Control: no-store` and
`X-AmneziaGeo-Subscription: 1`. Its quoted `ETag` is the lowercase SHA-256 digest of the response body and uses
the same calculation as the item revision in [the panel's service response](services.md).

## Pass a version to the subscription server

Put the group's ID on a single line in a private file. The export command writes the latest snapshot, including
a revocation, to a new private JSON file. Use a fresh output path for each export.

```bash
./AmneziaGeo.Server.Configs.Host export /path/to/private/group-id.txt /path/to/private/export.json
```

Transfer the file privately to the subscriptions server and publish it there with the same account and
`Subscriptions__Directory` as its HTTPS process.

```bash
./AmneziaGeo.Server.Subscriptions.Host publish /path/to/private/export.json
```

Each server uses its own stored copy. Repeat the export and local publish after an update or revocation you want
to deliver through the subscription. Give users the individual HTTPS URL for a direct download. Publish the
snapshot to the [subscription server](subscriptions.md#standalone-subscription-server) for configuration
discovery, automatic refresh, and device holds. The VPN endpoint answers hello and advertises its features.

## Replicate with linked servers

The **AmneziaGeo** role shares selected VPN configurations through **Routing → Linked servers**.
The compatibility host keeps the original `Configs__*` settings and individual profile URLs. For new
links it uses the **Subscriptions** role. Run the commands below with `AmneziaGeo.Server.Configs.Host`
and its original data directory on that host. Old `configs` links grant no new permissions. Pair the
subscriptions role explicitly. An old trusted link permits no private recovery. Only an explicitly
owned node may receive private copies.

Keep owner publications in `configs.db` or `subscriptions.db` and link state in `federation/exchange.db`.
If the service reports ambiguous ownership, stop it and keep the original files together with their
SQLite sidecars. Restore the separately verified stores to their respective paths, then retry startup.
Do not import a replica as a local publication. Migration invalidates legacy private downloads and
recovery tickets. Repeating startup retains current owner publications and their versions.

For a group of profiles published on a standalone **Subscriptions** server, run the CLI as the
service account with the same environment and data directory as the HTTPS process. Each node needs
its own identity, HTTPS certificate and data directory. Each must trust the other's certificate.
Use the HTTPS listener root for standalone services. Include the configured panel path for a panel.
Set `Federation__AllowedPrivateAddresses__0` and subsequent entries for explicitly permitted private
peer addresses.

On the sender, create an invitation. Transfer it privately to the receiver within 15 minutes.

~~~bash
umask 077
./AmneziaGeo.Server.Subscriptions.Host federation invite https://publisher.example.net:2096/ send > invitation.txt
~~~

On the receiver, inspect the offer and accept it. Check the address and direction before pairing.

~~~bash
./AmneziaGeo.Server.Subscriptions.Host federation inspect /private/invitation.txt
./AmneziaGeo.Server.Subscriptions.Host federation pair https://mirror.example.net:2096/ receive /private/invitation.txt
~~~

On each side, run `./AmneziaGeo.Server.Subscriptions.Host federation list`. Set `peer_id` to the
other server's `serverId` reported by the local CLI. On the sender, save the local publication ID
in a private one-line file. To share the public details of all its profiles, run the following.

~~~bash
./AmneziaGeo.Server.Subscriptions.Host federation grant-public "$peer_id" /private/group-id.txt
./AmneziaGeo.Server.Subscriptions.Host federation refresh "$peer_id"
~~~

The returned URL serves JSON without client credentials. For full profiles, first verify that the
recipient is authorized to hold private keys. On **each** server, enable ownership for this role
using the corresponding local peer ID.

~~~bash
./AmneziaGeo.Server.Subscriptions.Host federation policy "$peer_id" subscriptions own on
~~~

On the sender, explicitly grant the full publication. Keep the resulting URL private.

~~~bash
./AmneziaGeo.Server.Subscriptions.Host federation grant "$peer_id" /private/group-id.txt
./AmneziaGeo.Server.Subscriptions.Host federation refresh "$peer_id"
~~~

The full subscription URL serves every member of the accepted snapshot. Use
`/api/federation/configs/<mirror-token>/<memberId>` to download a single member.
The receiver can serve the last accepted snapshot for up to 24 hours during an outage.

Use `federation revoke-public <peer-id> <group-id-file>` for public details and
`federation revoke <peer-id> <group-id-file>` for full copies. Refresh the link to deliver
revocation. On the receiver, `federation policy <peer-id> subscriptions own off` withdraws full
downloads and recovery immediately. Use `federation remove <peer-id>` to remove the link.
Keep the `federation` subdirectory private and include it in backups that preserve server identity.
See [access and recovery](outbounds.md#replicate-subscriptions-and-configurations) for more details.
