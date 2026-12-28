# Where the panel answers

The panel holds where it answers itself, on the **Server** and **Certificates** tabs of **Settings**. What
it holds is taken at start: `Save`
writes a change down, and it takes hold after `Restart`, the button that shows in the header while a saved
change waits for it. `Cancel` drops what is not saved yet, and an edit left unsaved stays while other pages
are opened. The language and the name template take hold at once. The subscriptions of the clients have a tab
of their own and take hold without a restart, see [subscriptions.md](subscriptions.md).

| Setting | What it does |
|---|---|
| Listen addresses | the addresses of the host the panel binds, empty for every address it carries |
| Listen domains | the names the panel answers to, empty for any; a request carrying another name answers 404, a caller from the loopback is let through |
| Port | the port the panel binds, 8443 when nothing is set; a port the firewall of the host closes is named under the field, with `Open` next to it where the panel may change the firewall, `POST /api/panel/open`, and `Open on save` for a new port; a new port it closes is not saved until it is opened, and a save that moves a port held open asks whether the old one stays open, see [firewall.md](firewall.md) |
| Path | what follows the port, `/` for the root: `/panel/` puts the panel there and everything outside it answers 404 |
| | a panel that holds no settings yet takes `/<16 letters and digits>/`, so the way in is not guessed |
| Certificate domain | a directory of `/etc/letsencrypt/live`, picking one fills the two paths below it |
| Certificate path | the chain in PEM, empty for the certificate the configuration names |
| Certificate key path | the key of that chain, taken together with it |
| Language | the language the panel opens in, until the browser is told otherwise |
| Config name template | the name the configuration of a client goes by in the file, the `vpn://` link and the subscription, see [clients.md](clients.md) |
| Receive prerelease versions | whether the panel offers the prereleases of the panel as well, see [updates.md](updates.md) |

`POST /api/panel/restart` stops the server, systemd starts it again, or compose in a container. `GET /api/panel` carries `pending`,
true while the saved settings differ from the ones the panel started under; the language, the prereleases and the
name template do not count. It carries `secure` as well, whether the panel speaks TLS once it starts under the saved
settings, and `running`, the port, the path and TLS the panel answers under now. After a restart that moves the
panel the page goes to the new address by itself: the new path on the same address, and the new port and scheme
too when the page is opened on the port the panel listens on.

The page of the panel carries the path in its `base` tag, so the interface and `/api` follow the panel
wherever it sits.

## The first start

Until the panel holds settings of its own, the `Web:Listen` list of `appsettings.json` names what it binds.
Each entry is an address or an interface of the host with a port:

| Entry | Binds |
|---|---|
| `*:8443` | every address of the host |
| `127.0.0.1:8443` | that address alone |
| `[::1]:8443` | an address of the sixth version, in brackets |
| `lo:8443` | every address the `lo` interface carries |
| `wgadmin:8443` | every address the tunnel carries, so the panel answers inside it and nowhere else |

```json
{
  "Web": {
    "Listen": [ "lo:8443", "wgadmin:8443" ]
  }
}
```

The panel returns HTTP 404 for administrative requests sent to an endpoint's VPN address. When the built-in
update server shares the panel port, VPN clients can use HTTPS GET and HEAD for public release manifests
and files. They cannot list, publish or delete releases through this address. For separate access rules,
[use a dedicated update port](services.md#client-updates-over-vpn).

Addresses of an interface are read once, at start. An interface brought up later carries no listener until
the server is restarted, and one the host does not carry at all is written down in the log and skipped. When
nothing in the list resolves, the server refuses to start and says so.

Link-local addresses are left out.

The same list is moved by environment variables, one per entry:

```
Web__Listen__0=lo:8443
Web__Listen__1=wgadmin:8443
```

The list becomes the settings the panel starts holding: the port of its first entry and every address behind
the entries carrying that port, `*` for every address of the host. From then on the panel rules, and the list
is read again only when the settings are dropped from the database.

The path comes with them. A panel that holds no settings yet takes `/<16 letters and digits>/`, made up
once at that first start, written down with the other settings and named in the log:

```
the panel answers from *:8443 under /l4kg8s0xq1zc7ab2/
```

`journalctl -u amneziageo-server | grep "the panel answers"` reads it back, `amneziageo-server-cli init` names
it as its last line, and **Settings** > **Server** > **Path** shows it. `Web:Path` names another path instead,
`/` puts the panel at the root:

```
Web__Path=/
```

A panel that already holds settings keeps the path it has.

A `panel` command of the utility run before that first start writes the same settings down first, from the
`Web__Listen__<n>` and `Web__Path` variables it runs under, `127.0.0.1:8443` when there are none, as the package
and the image start the panel. The command then changes only what it names, and the first start keeps what
was written. On a package `amneziageo-server` hands the utility the `Web__` lines of
`/etc/amneziageo-server/server.env`.

A panel whose address another program holds writes one line, `the panel did not start: Failed to bind to
address ...: address already in use; free the port or move the panel with 'amneziageo-server panel set --port
<port>'`, and leaves with the code 1; under systemd it is started again every three seconds until the port is
free or the panel is moved. The settings of the first start are written before the panel binds, so by then
`server.env` no longer moves it: the command does.

## On the port of the services

The panel shares the TCP port of the services of the endpoints, see [services.md](services.md): giving it the
port they serve on is all it takes. The panel then answers the hello, the measurement, the websocket of the
tunnel and the subscriptions on that port itself, and no listener of its own is raised for it, so the server
answers one TCP port to the world.

The panel shares a port at the root as well as under a path: the services answer their own paths first and leave
the rest to the panel. The one thing refused is the very path the websocket of an endpoint on that port comes
under: saving the panel that way is refused with `panel-path-taken`, which names the endpoint, see
[services.md](services.md). A shared port always answers over TLS: under the certificate of the panel when it has
one, under a certificate the panel makes for itself when it has none.

## Under a certificate

`Web:Certificate` names the certificate chain in PEM and `Web:CertificateKey` the private key behind it.
With both named every entry of the listen list answers over TLS, with neither the panel answers plainly.
Naming a pair of paths in the panel does the same, and picking a certificate domain there fills them with
`fullchain.pem` and `privkey.pem` of that directory.

```json
{
  "Web": {
    "Listen": [ "*:8443" ],
    "Certificate": "/etc/letsencrypt/live/example.org/fullchain.pem",
    "CertificateKey": "/etc/letsencrypt/live/example.org/privkey.pem"
  }
}
```

`Web:CertificateRoot` moves the directory the certificate domains are looked for in, `/etc/letsencrypt/live`
by default.

`Web:Proxies` names the reverse proxies whose `X-Forwarded-Host`, `X-Forwarded-Proto` and `X-Forwarded-For` the
panel reads; a request from any other address is taken as it arrives. Behind a proxy this is what makes the
subscription link of a client carry the name clients reach the server by instead of the address the request came
in on. The list is empty by default, and a panel with no proxy in front of it needs nothing here.

```json
{
  "Web": {
    "Proxies": [ "127.0.0.1", "10.0.0.2" ]
  }
}
```

A name told in the panel outweighs all of this: the subscription takes its own domain first, then the domain of
the panel, and only then the host the request carried.

The chain is read again whenever the file behind it changes, so a renewed certificate is taken without a
restart. A certificate the settings name and the host does not carry stops the server at start.

Saving a pair in the panel reads both files and refuses one that does not load, with a code that names the
file: `certificate-` for the chain, `certificate-key-` for the key.

| Code | Means |
|---|---|
| `certificate-no-folder`, `certificate-key-no-folder` | the folder of the file does not exist |
| `certificate-not-found`, `certificate-key-not-found` | the file is not there |
| `certificate-is-folder`, `certificate-key-is-folder` | the path names a folder, not a file |
| `certificate-denied`, `certificate-key-denied` | the panel has no access to the file |
| `certificate-unreadable`, `certificate-key-unreadable` | the file does not read |
| `certificate-empty`, `certificate-key-empty` | the file is empty |
| `certificate-invalid` | the file holds no valid certificate |
| `certificate-key-invalid` | the file holds no valid private key |
| `certificate-key-encrypted` | the private key is locked by a password |
| `certificate-key-mismatch` | the private key belongs to another certificate |

## The processor

The websocket of a tunnel passes the panel on its way to the `wstunnel` of its endpoint, so every packet of such a
client crosses the threads of the panel. Two settings keep that cheap, and neither changes what the panel answers.

The threads of the pool wait for work without spinning first: `AmneziaGeo.Server.Api.runtimeconfig.json`, which
lies beside the panel, sets `System.Threading.ThreadPool.UnfairSemaphoreSpinLimit` to `0`. A thread that spins
burns the processor for a while after every packet, which on a slow host costs more than the packet itself. The
variable `DOTNET_ThreadPool_UnfairSemaphoreSpinLimit` outweighs the file and takes a hexadecimal number: `46`
gives the spinning of the runtime back.

The web servers of the panel and of the services go on with a connection on the thread that read or wrote it,
instead of handing every read and every write over to another thread of the pool. `Web:Inline` set to `false`
(the variable `Web__Inline`) turns that off.

A request the panel answers may hold its thread for a while: a slow read of the database, a wait for its lock.
Every packet of a websocket needs a free thread of the pool, and once all of them are held the pool adds threads
slowly, one or two a second, so a few such requests at once kept the packets of every tunnel waiting for seconds.
The same file sets `System.Threading.ThreadPool.MinThreads` to `64`: the pool starts up to that many threads at
once when work waits for them. The web servers of the panel, the services and the subscriptions answer at most
32 requests at once, and the others wait for a free slot without holding a thread, so the requests never take the
threads the websockets need. The websockets of the tunnels, the measurements of speed and the host asking whether
the panel runs do not wait. `Web:Requests` (the variable `Web__Requests`) says how many requests are answered at
once, `0` answers every one at once. The variable `DOTNET_ThreadPool_ForceMinWorkerThreads` outweighs the file
and takes a hexadecimal number.

As variables of the panel, the ones that give the behaviour of the releases before back read as follows, the last
one set to the number of processors of the host in hexadecimal (`4` on four):

```
Web__Inline=false
Web__Requests=0
DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=46
DOTNET_ThreadPool_ForceMinWorkerThreads=4
```

## Running it

```
dotnet run --project amneziageo-server/AmneziaGeo.Server.Api
```

The web interface is built into `wwwroot` of the API and served from the same port, so the panel is at
`http://<address>:8443/`.

While the interface is being worked on, run Vite next to the server and open it instead: it reloads on every
change and sends `/api` on to the server.

```
npm --prefix amneziageo-web run dev
```

| Address | What answers |
|---|---|
| `http://<host>:8443/` | the server with the interface built into it |
| `http://<host>:5173/` | Vite, sending `/api` on to port 8443 |

## Paths

| Variable | What it moves |
|---|---|
| `AMNEZIAGEO_DB` | the database file, `/var/lib/amneziageo-server/server.db` by default |
| `AMNEZIAGEO_SIGNING_KEY` | the signing key, `/etc/amneziageo-server/signing.pem` by default |
