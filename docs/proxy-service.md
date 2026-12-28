# Proxy service

The proxy service supports WebSocket, HTTP GET/POST and QUIC. Direct WireGuard UDP remains available independently.

## Installation

Build the standalone package with `deploy/publish.sh --proxy`. Run its `install.sh` as root. It installs `amneziageo-proxy.service`, keeps releases under `/opt/amneziageo-proxy`, reads `/etc/amneziageo-proxy/proxies.json`, and writes runtime state under `/var/lib/amneziageo-proxy`. No VPN interface, WireGuard module, VPN panel or update service is required. The service uses no NET_ADMIN capability.

For a combined VPN installation use `install.sh --with-proxy`; `--without-proxy` disables proxy operation while retaining settings. A fresh VPN installation without an explicit selection omits the proxy service. Upgrades preserve the existing selection; legacy VPN installations keep proxy support. A whole package also accepts `install.sh --proxy-only`.

The VPN panel delegates native processes to the service over a root-only Unix socket, `/run/amneziageo-proxy/control.sock`. The panel retains HTTP listeners shared with hello, subscriptions and the panel itself. WS and HTTP backends bind loopback. QUIC binds UDP independently, including the number used by a TCP panel listener. The public UDP multiplexer can share a port between AmneziaWG and QUIC. TCP sharing is independent of UDP sharing. QUIC paths sharing one UDP port use one certificate; configured runtime and port validation still apply.

The standalone service accepts TCP connections directly from its catalog and requires no API/database. `amneziageo-proxy init <file>` creates an empty catalog. `amneziageo-proxy credential` produces a new credential for a local client. Store credentials in the private catalog and the client; do not include them in URLs or logs. Use a separate credential per client.

`proxy-install.sh --rollback` selects the previous proxy release. `--disable` stops the service without deleting configuration. `--remove` unregisters the service while keeping configurations and releases. Read logs with `journalctl -u amneziageo-proxy.service` and health from `/var/lib/amneziageo-proxy/status.json`. Invalid catalog updates stop their listeners and report `invalid-proxy-catalog`.

## Linked proxy servers

Select `role=components` and `components=proxy` in the installer answers. Both package and Docker
use the signed server artifact. Docker starts the proxy executable with its own directories and
control socket. It needs no Docker socket or network administration capability.

To enable signed catalog exchange, set `Federation__Port`, `Federation__Listen` (default `127.0.0.1`),
`Federation__Certificate` and `Federation__CertificateKey` in `/etc/amneziageo-proxy/service.env`.
Use a free HTTPS port, a PEM chain trusted by the peer and its private key. Restart the service
after changing these values. For private peers, set `Federation__AllowedPrivateAddresses__0` to the
peer IP and increment the index for additional addresses. Use the same environment for CLI commands.

```bash
umask 077
amneziageo-proxy federation invite https://edge.example.net:9443/ send > invitation.txt
amneziageo-proxy federation list
amneziageo-proxy federation policy "$peer_id" proxy publish-to-clients on
amneziageo-proxy federation refresh "$peer_id"
```

Apply the invitation at the receiving server before listing peers. Use `both` only for two proxy
servers. The signed catalog carries live addresses, transports, authentication requirements and
destination hashes. Credentials remain private. A standalone node has no local VPN destinations,
so a local-only proxy offers no paths to a remote VPN. Use `federation remove <peer-id>` to revoke a link.

## Built-in proxy controls

In **Proxy server**, **This server** shows whether the local component is built into the panel, installed as a package or installed in Docker. A stopped built-in proxy with an empty catalog displays **Not configured**. To start it, add or enable a proxy hosted on that server. Stopping the built-in proxy closes its listeners and keeps the catalog and its enabled switches. The stopped state survives a panel restart. The operator needs the permissions to manage access and proxies.

## Catalog and remote hosts

Open **Proxy server** from the sidebar. The public host, port and path are published to clients. The Server port is the local listener for a hosted proxy and defaults to the public port. Set a different listener when a reverse proxy, such as Nginx, accepts the public connection. Select WebSocket, HTTP or QUIC. HTTP selects GET or POST. All transports require TLS; QUIC uses TLS 1.3. The editor has no cleartext option. Certificate trust/name or an explicitly configured SHA-256 pin is required. The existing certificate files and renewal mechanism apply. HTTP GET uses the AmneziaGeo mark.

The public Host/port/path are advertised to clients. The server port can override the public port; paths remain unique by the existing shared-port rules, independently of Host. `originHttp` remains a legacy contract field, but cleartext origin operation is rejected by the current policy. Public CDN TLS does not replace protected origin TLS. Compatibility retains identities and selections, not permission to start an invalid connection.

Clear “Run on this server” to publish a proxy hosted elsewhere. Certificate file paths then describe that host and are not read locally. `GET /api/proxies/{id}/export` under the proxy-management scope produces a standalone catalog with the credentials of clients whose effective proxy lists include that proxy. Transfer it through an authenticated channel to the proxy host. Repeat the export after changing template/client access. The proxy root secret, WireGuard keys and catalog-signing key are not exported. Combine entries into one version-1 service catalog when publishing several proxies.

The catalog contains `version: 1` and a `proxies` array. Each entry carries `id`, `name`, `transport` (`websocket`, `http`, `quic`), `host`, `port`, `path`, `credentials`, `useCertificate`, and optional `listenPort`, certificate paths, `originHttp` and `targets`. HTTP requires `protocolVersion: 2` and `httpMethod: GET|POST`. `targets` uses the existing `restricted`/`destinations` policy; restricted entries preserve destination boundaries for all transports. Other protocol versions are rejected.

## Destination scope

Access tokens, anonymous mode and client integration are described in [Proxy access contract](proxy-frontend-contract.md).

The panel offers three destination modes independently of the public proxy host, TLS certificate and CDN:

* **Local interfaces only** is the default for a new proxy. The management API stores `targets: { "restricted": true, "destinations": [], "local": true }`. The panel expands it from enabled VPN interfaces: their configured endpoint hosts, interface addresses, and IPv4/IPv6 loopback, paired with each interface's own UDP port. It does not authorize unrelated UDP ports or disabled interfaces. Set each interface's public endpoint host explicitly when clients use a domain or an address different from the interface addresses.
* **Specified addresses and domains** stores `restricted: true`, `local: false`, and one to 64 exact host/UDP-port pairs in `destinations`. It authorizes precisely those pairs, including local destinations only when listed. Domain identity follows its configured DNS resolution; specifying a domain does not authorize arbitrary aliases or addresses returned by a client's resolver.
* **Any destination** stores `restricted: false` and `local: false`. It preserves the existing authenticated unrestricted forwarding mode.

Local policies are expanded before generating WS, HTTP GET/POST and QUIC backend rules, checking WS handshakes/probes, exporting a standalone catalog, and publishing hello. An unexpanded local policy, missing local interfaces, malformed policy or expansion exceeding the existing 64-destination limit never becomes unrestricted. Existing catalog entries without `local` retain their previous selected/any policy. API updates omitting `targets` or sending `targets: null` preserve the stored policy. No credential, proxy id, catalog source or template membership is regenerated.

Both hello contracts (`proxies` version 1 and `proxiesV2` version 2) add `scope: "local"|"selected"|"any"` to each item. `targets` retains its existing concrete `restricted`/`destinations` representation: local policies publish the expanded allowlist, selected policies publish their exact allowlist, and unrestricted items omit the effective restriction. Existing clients can use `targets` without recognizing `scope`; clients using `scope` should still filter configurations against the effective `targets`. A catalog without automatic failover can include proxies for other destinations. An automatic offer includes only proxies that allow the configuration's VPN host and UDP port.

Changing an interface updates local policies when services settle; HTTP and QUIC also refresh through the existing runtime watcher. Exported standalone catalogs contain a concrete snapshot of the management server's permitted destinations. Repeat the export after changing relevant interface hosts, ports, addresses or enabled state. Destination restrictions are enforced by the proxy backend in addition to the client-side choice filter.

## HTTP transport

GET is bodyless. Uplink datagrams use `X-WG-Data`; downlink uses responses to polling requests. POST carries the same framed datagrams in its body. All operations of a POST endpoint use POST, including challenge and pull. Methods are selected explicitly; there is no fallback between GET, POST, WS, QUIC or direct UDP. Datagrams are limited to2048 bytes and upload batches to4096 bytes.

Both modes use the signed v2 protocol. The signed exchange uses a key identifier and MAC. When Authorization is configured, the private token also travels as `Authorization: Bearer <token>` over TLS. HKDF request/response/challenge keys, public key identifier, boot epoch, monotonic timestamp and nonce authenticate each exchange. The request MAC includes the actual method, path, query and payload hash. Response signatures and replay rejection remain enabled. The existing `http-get.v2` key-domain labels are retained for compatibility.

For a GET-only CDN select HTTPS GET, with HTTPS from the CDN to the origin as well. It uses neither POST nor WebSocket, CONNECT or a GET body. Forward Authorization and protocol headers to the origin; do not cache authenticated exchanges or log access tokens. A resource limited to cleartext origin HTTP is incompatible with the current policy. GET support alone does not verify a CDN resource.

## Compatibility and hello

The original `proxies` feature remains version1 and contains only supported GET/WebSocket projections. GET keeps the legacy `xhttp`/`vless` DTO names and includes explicit `xhttp.version: 2` and `scheme`. This is the custom signed HTTP protocol. It does not launch Xray. Plain WS, POST and QUIC are not inserted into the old catalog.

The additional `proxiesV2` feature is version2. Its entries use canonical transport names, `tls.enabled`, HTTP `{version: 2, method, dataPlacement}` and QUIC `{version: 1, protocol: webtransport, datagrams: framed-stream}`. Source identity, signatures, template order and destination restrictions persist. Older clients ignore the new feature and retain UDP/WS support.

Legacy GET prototype entries are adopted only when a persisted v2 runtime profile matches their path and known derived credentials. Their identifier, root secret, public TLS defaults, template links and restrictions remain intact. An unproven `xhttp` entry is not run or advertised as GET; the panel reports `legacy-xhttp-requires-explicit-http-conversion`. Explicitly selecting HTTP GET/POST converts it while retaining identity and credential derivation. New clients must not infer a custom GET protocol merely from an old XHTTP label without a version marker.

The QUIC runtime is built separately from the source pinned in `deploy/quic.commit`. `quic-udp-only.patch` makes the dedicated server use UDP without taking the same TCP socket. WS and signed HTTP retain their existing runtime. No Git merge is part of this build.

## Docker distribution and current beta limit

The official v1.0.3.3-beta.1 images include the WS/HTTP runtime, QUIC runtime
and isolated proxy host for amd64 and arm64. Both normal and isolated startup
checks run during the image build. The host still supplies AmneziaWG kernel
support. Existing manual runtime mounts are not needed for a fresh deployment;
remove a local workaround only after verifying its replacement.

HTTP GET with a private token can fail at the challenge with HTTP 404 /
`proxy-bad-answer` against client v1.11.4.1-beta.1 (AG-787). The Authorization
guard and advertised private-token behavior are inconsistent. These beta
releases do not contain the fix. Docker startup checks do not verify this data
path. Do not disable TLS or access restrictions to work around the failure.
