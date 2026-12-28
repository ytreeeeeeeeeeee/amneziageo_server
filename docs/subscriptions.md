# The subscriptions

A subscription is an address a client application reads its configurations from and comes back to on its own.
The panel hands the subscriptions out the way x-ui does: every client carries the name of a subscription, and a
subscription carries every client under its name, so one person with several devices reads all of them from one
address.

## Rights

| Route | Right |
|---|---|
| `GET /api/subscription` | `access:write` |
| `PUT /api/subscription` | `access:write` |
| `POST /api/subscription/open` | `access:write` |
| `GET /<path>/<subscription>` | none, the name of the subscription is the secret |
| `POST`, `DELETE /<path>/<subscription>/hold` | none, the device names itself in `X-Hwid`, see [devices.md](devices.md) |
| `GET /<path>/<subscription>/<number>` | none, the name of the subscription is the secret: the file of one configuration of the subscription alone, in plain text, the way the hello names it in `configs`, see [services.md](services.md) |

The subscription of a client is written out only to a caller that holds `clients:write`, the same as its
private key: whoever reads a subscription takes the private keys of its clients.

## The settings

Open **Subscriptions** from the sidebar where the subscription component is installed. The settings below apply to the built-in service. `Save` takes hold at once: the panel
binds the port of the subscriptions anew and, when the host refuses it, keeps the settings it had before and
says why. `Cancel` drops what is not saved yet.

| Setting | What it does |
|---|---|
| Enabled | whether the panel hands the subscriptions out, off by default |
| Listen addresses | the addresses of the host the subscriptions bind, empty for every address |
| Listen domains | the names the subscriptions answer to, empty for any; the first one goes into the address a client is handed |
| Port | 2096 by default; the port of the panel puts the subscriptions next to it, under its certificate; a port the firewall of the host closes is named under the field, with `Open` next to it where the panel may change the firewall, `POST /api/subscription/open`, and `Open on save` for a new port, see [firewall.md](firewall.md) |
| Base path | what follows the port and goes before the path of a subscription, `/sub/` by default |
| Certificate | the chain and the key the subscriptions answer under, empty for the certificate of the panel |
| Update interval | how often a client reads the subscription again, 12 hours by default, 1 to 720 |
| Subscription name | The name sent to clients and shown on the subscription page. If left blank, the page shows the host name and the server omits the `Profile-Title` header. |

On the port of the panel the listen addresses of the subscriptions do not count, and their path may not be
`api`, `assets` or the path of the panel. A port of their own has to be let through the firewall of the host: by the
button next to the field, or item 23 of the menu, see [firewall.md](firewall.md).

With no domain of their own the subscriptions take the domain of the panel, and with neither the host the
request arrived on. Behind a reverse proxy that host is the inner one until the proxy is named in
`Web:Proxies`, see [serving.md](serving.md).

## What a subscription answers

`GET /<path>/<subscription>` answers 404 when no client carries the subscription. Otherwise the body is base64
of one `vpn://` link a line: one per client that is on, holds a private key and belongs to an interface that
is on. The link is the one the configuration window of the client shows, named by the template of the panel with
the host the subscription is read at for an endpoint without an address, see [clients.md](clients.md). The
revision the services offer is taken with the host of the address they hand out, so it matches the answer the
client gets there. A subscription whose clients are all
off answers an empty body, and the client application marks their configurations gone.

| Header | Holds |
|---|---|
| `Subscription-Userinfo` | `upload` and `download`, what the clients made today; `total`, their daily limits added up, 0 when one of them has none; `expire=0` |
| `Profile-Update-Interval` | the update interval in hours |
| `Profile-Title` | the profile title as `base64:`, left out when it is empty |
| `X-AmneziaGeo-Subscription` | `1`, the format of the answer: the AmneziaGeo client adds a subscription only when its first answer carries it |
| `Cache-Control` | `no-store` |
| `Vary` | `Accept`: a browser reads the same address as a page, see below |

The traffic is the one the panel counts day by day, see [clients.md](clients.md#traffic): it starts from
nothing at midnight of the host and does not start over when a peer or the interface is laid anew.

### The page for a browser

A request that names `text/html` in `Accept`, the way a browser does, takes a page instead of the base64. An
application that does not name it reads the links as before: the AmneziaGeo client asks for `text/plain, */*`,
and `*/*` alone does not count. The page shows:

- the profile title, or the host the subscription is read at without one; the name of the subscription, how many
  configurations it holds, the update interval, and the traffic of today against the daily limits added up;
- the cards of the export of a client in the panel: one with the QR code of the address of the subscription, and
  two a configuration, the same ones the base64 carries, under its name, its endpoint, the host and the port: the
  `.conf` file and the `vpn://` link. Each card copies its text or its picture and saves it.

The page speaks Russian to a browser that asks for it and English otherwise, and follows its light or dark scheme
with the colors of the panel.
It is built with the panel as `subscription.html` in its web root; a panel built without it answers a browser
with the base64 too. The page loads nothing from anywhere: its script, its styles and the subscription ride in it,
under `Content-Security-Policy` that lets nothing else in, with `Referrer-Policy: no-referrer`. It answers on every
place the subscriptions do: their own port, the port of the panel and the port of the services of an endpoint.

## The subscription of a client

A new client takes a subscription of its own, 16 Latin letters and digits, and so does a client taken by an
import; the migration gave one to every client the panel held before. The form of the client changes it: the
same name on several clients puts them into one subscription, an empty one takes the client out of the
subscriptions, the button next to the field makes a new one. The name takes Latin letters, digits, dash and
underscore, up to 64, and the case counts.

`GET /api/clients/{id}/config` carries `subscription`, the address the client reads it at, empty while the
subscriptions are off, the client carries none or holds no private key. The configuration window draws it as a QR code next to the
file and the link.

## When something is refused

| Code | Means |
|---|---|
| `bad-port`, `bad-listen`, `bad-domain`, `bad-certificate` | as on the Server tab, see [serving.md](serving.md) |
| `certificate-*`, `certificate-key-*` | the certificate files do not load, as on the Certificates tab |
| `bad-subscription-path` | the path is empty or takes letters the rules do not |
| `subscription-path-taken` | on the port of the panel the path is one the panel answers under, or the websocket of an endpoint comes under the very same path where the subscriptions answer |
| `bad-subscription-interval` | the interval is outside 1 to 720 hours |
| `bad-subscription-title` | the title is longer than 128 characters or breaks the line |
| `subscription-port-busy` | another service holds the port |
| `subscription-failed` | the host did not serve the subscriptions for another reason, the log says which |
| `bad-client-subscription` | the subscription of a client takes letters the rules do not or is too long |

A port the host refuses at start is written down in the log, and the tab shows the reason under its buttons.

## Standalone subscription server

The standalone host serves published subscriptions from its own SQLite store. It runs with the local store and
TLS certificate. The settings above continue to apply to subscriptions served by the panel.

Use the [component installer](install.md#install-standalone-components) to install the role as a
native package or Docker service.

### Build and run

Build the package from a source checkout with .NET 10 and the web dependencies installed.

```bash
staging=$(mktemp -d)
bash deploy/publish.sh --subscriptions "$staging/amneziageo-subscriptions"
```

The resulting tarball contains a self-contained executable and the browser page. Run the host from the
extracted directory as the account that owns the subscription data.

```bash
export Subscriptions__Directory=/srv/amneziageo-subscriptions
export Subscriptions__Certificate=/etc/ssl/subscriptions/fullchain.pem
export Subscriptions__CertificateKey=/etc/ssl/subscriptions/privkey.pem
./AmneziaGeo.Server.Subscriptions.Host
```

Both TLS paths must be absolute PEM paths readable by that account. The certificate must cover the name
clients use in the subscription URL.

| Environment setting | Default and purpose |
|---|---|
| `Subscriptions__Directory` | `/var/lib/amneziageo-subscriptions`, the directory holding `subscriptions.db` |
| `Subscriptions__Listen__0` | `127.0.0.1`, the first local IP address to bind. Set `Subscriptions__Listen__1` and subsequent entries for more addresses |
| `Subscriptions__Port` | `2096`, the HTTPS port |
| `Subscriptions__Path` | `sub`, the path prefix |
| `Subscriptions__Domains__0` | Optional first accepted HTTP host. Use `Subscriptions__Domains__1` and subsequent entries for more names. An empty list accepts any host |
| `Subscriptions__UpdateHours` | `12`, the refresh interval sent to clients, from 1 to 720 hours |
| `Subscriptions__Title` | Empty. Sets the subscription title for this listener |

`GET /health` returns HTTP 204 over TLS. To receive connections from other machines, set a listen address
reachable by those clients. Use `0.0.0.0` for all IPv4 addresses or `::` for both IPv4 and IPv6.

### Publish a version locally

Use the same account and `Subscriptions__Directory` for the server and the local publish command. Give the
account sole write access to the store directory and keep publication files private. The database and its
backups contain the subscription secrets and exported configurations.

```bash
./AmneziaGeo.Server.Subscriptions.Host publish /path/to/private/publication.json
```

A publication contains one complete subscription. The following example uses placeholders for profile material.
Replace them with a matching `.conf` export, `vpn://` link and client public key before publishing.

```json
{
  "format": 1,
  "id": "replace-with-a-private-subscription-id",
  "version": 1,
  "isEnabled": true,
  "configs": [
    {
      "memberId": 1,
      "endpointId": 1,
      "name": "Office",
      "interface": "awg0",
      "endpoint": "vpn.example.net:443",
      "fileName": "Office.conf",
      "text": "REPLACE_WITH_EXPORTED_CONFIG_TEXT",
      "link": "vpn://REPLACE_WITH_EXPORTED_LINK_PAYLOAD",
      "updated": "2026-12-04T10:00:00Z",
      "default": false,
      "required": false
    }
  ],
  "publicKeys": ["REPLACE_WITH_BASE64_CLIENT_PUBLIC_KEY"],
  "upload": 0,
  "download": 0,
  "total": 0
}
```

- `id` is the case-sensitive URL secret. Use up to 64 Latin letters, digits, hyphens or underscores.
- `version` is a positive integer scoped to that ID. Publish a higher version for every change. Repeating the
  current version with identical content succeeds without updating it. The store rejects older versions and
  different content for the current number.
- `configs` contains the ordered profiles exposed to clients. Use distinct positive `memberId` values and keep
  them stable between versions. Put the client-facing VPN endpoint in the export and use the exact `.conf` and
  `vpn://` pair for each profile. `endpointId`, `updated`, `default` and `required` carry the source metadata.
- `publicKeys` lists the WireGuard client public keys permitted to take a device hold, as base64 of 32 bytes each.
  List a key here if it should retain that permission even while its profile is absent from `configs`.
- `upload`, `download` and `total` are the published usage snapshot. Supply byte counts, with `total` set to zero
  for unlimited usage. The host serves these values until another version is published.

Publication replaces the served version in one transaction. An enabled subscription with no profiles has an
empty feed. To revoke access, publish a higher version with `"isEnabled": false` and empty `configs` and
`publicKeys`. The URL then returns 404. Publishing a higher enabled version restores the subscription at the
same URL. Previous versions remain private in the local database.

### Read a publication

Use `https://subscriptions.example.net:2096/sub/<id>` with the configured host, port and path. The usual feed
format, browser page and response headers are shared with the panel. `GET /sub/<id>/<memberId>` returns the
profile's plain-text `vpn://` link. The feed's `ETag` changes when the feed body changes. A device takes or
releases a hold with `POST` or `DELETE /sub/<id>/hold`, an `X-Hwid` header and the member public key in
`{"key":"<publicKey>"}`.

### Watch a subscription

The panel, standalone service and authorized full replicas support conditional `HEAD` requests
at the HTTPS subscription URL. Send the previous strong `ETag` in `If-None-Match`. The server
checks access and waits up to 25 seconds. A change returns HTTP 200 with the new `ETag` and
`X-AmneziaGeo-Subscription: 1`. An unchanged subscription returns HTTP 304. Neither response
contains configuration data. A client can then use `GET` and verify the downloaded content
against the announced revision.

After a disconnect, repeat the request with the last applied revision. A different revision
is reported immediately. Clients with public access to individual profiles use the signed
[linked server requests](outbounds.md) instead. A public copy cannot restore a lost private key.

### Replicate a publication

Link this service under the **Subscriptions** role using the [federation CLI](configurations.md#replicate-with-linked-servers).
Use `grant-public` to share public details for every profile in a publication. In **Partial** trust mode,
the server can only receive these details. Full copies require **Full** on both ends and a separate
`grant` for the publication. The recipient tracks updates and can serve the last accepted snapshot
for up to 24 hours during an outage. The original URL and device hold access remain with the issuer.

The public URL returns a JSON object with `view`, `role` and an ordered `profiles` array. Append
`/{memberId}` to a public subscription URL to read a single entry by its stable ID. A client needs
a matching local profile and keys to apply public updates. Initial setup requires a full profile
from an authorized owner.

In the panel, open the recipient under **Subscriptions** and enable **From us**. Use **Subscriptions
to share** to grant **Without keys** or **With keys** access. A full grant requires **Full** trust on
both sides. An entire-subscription grant includes future members and follows the source order.
Individual grants apply to the selected profiles. Enable **Publish to clients** with a public grant
to advertise its backup address to the app. See [the two views and their permissions](outbounds.md#replicate-subscriptions-and-configurations).
