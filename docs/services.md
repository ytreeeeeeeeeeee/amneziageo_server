# The services of an endpoint

Every endpoint that is turned on answers on a TCP port besides its UDP one. On that port the panel tells a
client what the server offers it (hello), measures the speed of the way to the server and, when the endpoint
says so, takes the tunnel inside a websocket. The other way round the panel tells the application of a client
that is turned off to take its tunnel down. The services need no settings of their own: they follow the
endpoint.

## The port

The services take the TCP port with the number of the UDP port of the endpoint. `Services port` in the form of
the endpoint (`servicesPort` in `POST /api/configs` and `PUT /api/configs/{id}`) moves them to another port, 0
keeps the number of the endpoint. A port outside 1 to 65535 is refused with `bad-services-port`.

Endpoints share a port: naming the port another endpoint already serves on leaves one listener answering for
all of them, and the key of the client in the token says which endpoint a request belongs to. A new endpoint takes
the number of its own port.
Removing an endpoint takes down its own front and leaves the port to the endpoints that stay on it. The panel
answers on the port itself when it holds that port, see [serving.md](serving.md).

The file of a client carries the port only when it was moved, as the line

```
# AmneziaGeo Services = 8446
```

in `[Interface]`; otherwise the client takes the port of the endpoint. Other applications read the line as a
comment. The link and the subscription carry nothing else of the server.

An endpoint whose services moved keeps answering them on the TCP port with the number of its UDP port as well,
unless another endpoint answers its own services there or the subscriptions or the releases of the client take that
port apart from the panel: a file handed out before the move carries no line and asks there, and the hello tells it
where the services moved, see `services` below. When the host holds that port for another service, the panel says
so in its log and the services stay on their own port.

The port answers under TLS: the certificate of the panel when it has one, see [serving.md](serving.md), and a
certificate the panel makes for itself at start when it has none. A client does not check it: the token below
proves the client, and what the server answers is sealed for that client alone.

Holding the ports of the endpoint open, item 23 of the menu of the server, opens the TCP port of the services together
with its UDP port, and the TCP port with the number of its UDP port while the services moved, see
[firewall.md](firewall.md).

## The token

A client proves the keys of its file, and every request carries the same four fields:

| Field | Holds |
|---|---|
| `key` | the public key of the client, in base64 |
| `time` | the clock of the client, in seconds since 1970 |
| `nonce` | 16 random bytes, in base64 |
| `proof` | `base64(HMAC-SHA256(shared, "amneziageo-hello\n" + key + "\n" + time + "\n" + nonce))` |

`shared` is X25519 of the private key of the client and the public key of the endpoint, the secret the
endpoint counts from its own private key and the public key of the client. The server takes a token whose time
stands within five minutes of its own clock and takes each nonce once.

## Hello

`POST /api/hello` with the token as its JSON body. Beside the four fields of the token the body may carry `says`,
what the application says about itself: `{ "iv", "data" }`, the body `{ "disconnect": true }` or
`{ "disconnect": false }` sealed the way the answer is, under the key `HKDF-SHA256(shared, salt = the bytes of
the nonce, info = "amneziageo-says")`. An application that says `false` takes no signal to disconnect, see
[The signal to disconnect](#the-signal-to-disconnect); a body without `says`, or one that does not open, reads
as an application that takes it. The answer is sealed:

```
{ "iv": "<12 bytes in base64>", "data": "<sealed bytes and the tag of 16 bytes, in base64>" }
```

under AES-256-GCM with the key `HKDF-SHA256(shared, salt = the bytes of the nonce, info = "amneziageo-reply")`.
Opened, it reads

```
{ "server": "amneziageo", "version": "0.0.1.0", "client": "<name>", "features": { ... } }
```

and `features` carries what the server offers this client, each under its name:

| Feature | Arguments | Offered when |
|---|---|---|
| `websocket` | `port`, `path` | the endpoint takes the tunnel inside a websocket on that port under that path |
| `inbound` | `mode`: `server` or `network` | the client lets connections in from the tunnel, see [clients.md](clients.md) |
| `disconnect` | `port`, `from`, `allowed` | the endpoint and the client carry an address and the panel does not keep the client from the signal: the TCP port the application takes the signal to disconnect on, the addresses the signal comes from, and `allowed`, true, which leaves the choice to take the signal to the application, see [The signal to disconnect](#the-signal-to-disconnect) |
| `speed` | `inside`, `outside` (each `down` and `up`), `limit`, `expires` | always: where to measure and until when |
| `services` | `port`, `inside` | always: the TCP port the services answer on at the host of the endpoint, and where they answer inside the tunnel, plain on a port of their own and under TLS on the port the panel shares, empty where the endpoint holds no address there |
| `subscription` | `url`, `revision`, `pin` | the subscriptions are on and the client has one: where it reads it and what it hands out now |
| `sources` | `items`, each `name`, `kind` (`geoip` or `geosite`) and `url` | the panel has a geo source on: the sources the client adds when it holds none at the address, and moves to the address when it holds one under the name |
| `presets` | `lists`, each `name`, `rules`, `allUdp`, `full`, `id`, `updated`, `default`, `source` and `readOnly`, and `only` | the template of the client names routing presets: the lists the client takes by `id`, each with the time it was last changed, whether it is on by default, the name the configuration of the client goes by and whether the client keeps it read-only; `only` keeps the configuration to these lists, see [templates.md](templates.md) |
| `configs` | `items`, each `id`, `name`, `updated`, `revision`, `default`, `required` and `url` | the subscriptions are on and the client carries one: the configurations its subscription hands out, each with the identifier it is asked by at the address of the subscription, the time it was last changed, the mark of its file, whether the client makes it active while it has none, whether it takes a newer file without asking, and the address the file is fetched at, see [subscriptions.md](subscriptions.md) |
| `default` | none | the endpoint is the one the panel marks default: the client makes the configuration of this hello the one it connects with while it has none, see [configs.md](configs.md) |
| `updates` | `sources`, `url`, `default`, `pin` | Client updates are enabled and at least one source remains. The last three fields describe the first source for older clients. See [Client updates over VPN](#client-updates-over-vpn). |
| `update` | `required`, true | the endpoint is marked to be updated without asking: the client reads the file of its configuration again, replaces the one it holds and says the configuration was updated, see [configs.md](configs.md) |
| `dns` | `mode`, `servers`, `resolver` | always: what the client, its template or the server picked for the `DNS` line of the file (`routing`, `panel`, `network`, `own` or `endpoint`), the name servers of that line, none for `network`, and the addresses the resolver of the panel answers the client on inside the tunnel while it runs, see [dns.md](dns.md#the-name-servers-of-a-file) |

A client leaves out a feature or an argument it does not know, and takes a feature the answer leaves out as not
offered: an application older than `id` reads `name`, `rules`, `allUdp` and `full` of a list and adds it by name.

The mark of a configuration is the digest of the file its `url` hands out: a client that read the file before
compares the mark of the hello with the one it holds and reads the address again only when the two differ. A file
it does not hold is fetched and added to the catalogue of the application, and a configuration the server marks
`default` becomes the one the application connects with while it has none. A configuration the server marks
`update` with `required` is read again by the application itself, replaces the one it holds and is named to the
user as updated, without a question.

A token that does not hold is refused with `{ error, message, time }`:

| Status | Code | Behind it |
|---|---|---|
| 400 | `bad-request` | the body is not a token |
| 403 | `bad-key` | the key is not 32 bytes in base64 |
| 403 | `bad-nonce` | the nonce is not 16 bytes in base64 |
| 403 | `stale-time` | the time stands more than five minutes off; `time` carries the clock of the server |
| 403 | `unknown-peer` | the endpoint carries no such client, the client or the endpoint is off |
| 403 | `bad-proof` | the proof does not come from the keys |
| 403 | `replayed` | the nonce was already taken |

## Client updates over VPN

For the built-in catalogue, the server checks the VPN interface, IP family and destination TCP port
against the active UFW rules. It omits a blocked address from the next `hello` and keeps the remaining
sources in their configured order. If the server cannot determine access, it keeps the source and
reports the uncertainty in **Overview** and **Diagnostics > Services**.

To keep the administration port private, choose a separate update port and allow TCP access to that
port from the intended VPN clients. Alternatively, configure another update source. Run **Check services**,
reconnect the client and check for updates. A timeout indicates that the connection or request did not
complete. An HTTP 404 for `stable/update.json` can mean the catalogue has no stable package yet.

## The measurement

The hello hands out a pass for five minutes, and a new hello of the same client drops the pass it held.
`inside` points at the first address of the interface, reached through the tunnel, `outside` at the host of the
endpoint, or at the host the hello came to when the endpoint names none.

| Route | What it does |
|---|---|
| `GET /api/speed/down?bytes=<n>&ticket=<pass>` | sends `n` bytes, 25 000 000 by default, 100 MiB at most |
| `POST /api/speed/up?ticket=<pass>` | reads the body, 100 MiB at most, and answers `{ bytes }` |

A pass measures one leg at a time: a second one while the first runs is refused with `measuring` (429), a pass
the server does not hold with `unknown-ticket` (403).

## The signal to disconnect

Turning a client off in the panel tells its application to take the tunnel down the way its user would, so a
machine that was reached through the tunnel comes back on the network it stood in. The hello names where the
application takes the signal: `port`, 28561, at the address the client carries inside the tunnel, and `from`,
the addresses of the interface of the endpoint. An application of AmneziaGeo listens there while its tunnel
stands and lets that port in from those addresses alone, whatever its access from the tunnel says, see
[clients.md](clients.md).

The signal goes to a client only while both sides agree to it. The panel keeps a switch per client, on by
default, see [clients.md](clients.md): with it off the hello offers no `disconnect` and the panel sends nothing.
The application keeps a switch per configuration and shows it where the hello carries `allowed`: with it off
the application does not listen and says so in `says` of its hello, and the panel sends it nothing either.

The panel opens a TCP connection from the host to the first IPv4 address of the client, to its first address
when it carries none, while the interface still carries the client, and the two sides say three lines of JSON:

| Line of | Says |
|---|---|
| the application | `{ "nonce": "<16 random bytes in base64>" }` |
| the panel | `{ "iv", "data" }`, the body `{ "signal": "disconnect", "taken": false }` sealed the way the answer of the hello is, under the key `HKDF-SHA256(shared, salt = the bytes of that nonce, info = "amneziageo-signal")` |
| the application | `{ "iv", "data" }`, the body `{ "signal": "disconnect", "taken": true }` sealed under the same key |

The application takes the tunnel down once its answer has left. It takes no signal that opens under another
key, carries another word or comes from another address, so a neighbour in the tunnel network takes no tunnel
down. The panel waits three seconds for the connection and for each line. What the signal came to goes to the
journal, and a signal that was not taken is kept with the client, see [clients.md](clients.md).

## The websocket

`WebSocket proxy` in the form of the endpoint (`webSocket` in the API) lets a network that passes nothing but web
traffic carry the tunnel. The panel then runs one `wstunnel` per endpoint on `127.0.0.1`, at port
`61000 + id % 4000`, whose whitelist lets it reach the UDP port of its own endpoint on the loopback and nothing
else. On a port several endpoints share, the path of the websocket says whose front the upgrade goes to.

`WebSocket path` next to the port of the services (`webSocketPath` in the API) names the path the websocket
comes under: one part of letters, digits, `-` and `_`, up to 64, or `bad-websocket-path`. A new endpoint takes 16
letters and digits made up for it; an endpoint of the releases before keeps `v1`, the path every endpoint came
under then, so the clients it already has go on. Leaving it out of `POST /api/configs` makes one up, out of
`PUT /api/configs/{id}` keeps the one held. The hello names the path next to the port, and the whitelist of the
front lets that path alone in.

The panel, the subscriptions and the services of the endpoints may all answer on one TCP port; they part by path.
The websocket of an endpoint may not come under the very path the panel, the subscriptions or the websocket of
another endpoint answer under on its port: adding or changing the endpoint with the websocket on is refused with
`websocket-path-taken` (409), and the message names which of them holds the path. Endpoints of the releases before
may still share a path on one port, `v1` above all, and the front lets none of them in under it: the panel parts them
when it starts. The endpoint with the smallest number keeps the path, every other one takes 16 letters and digits made
up for it, and the log names each of them in a warning without the path. Their clients take the new path from the
hello, a new config or the subscription. The UDP ports of the endpoints are theirs alone, see [configs.md](configs.md).

The client opens

```
GET /<the path of the endpoint>/events HTTP/1.1
Sec-WebSocket-Protocol: v1, authorization.bearer.<the token of wstunnel>
```

on the port of the services, and the panel hands the upgrade to the `wstunnel` of the endpoint the path names.
The path is all that lets a websocket in, so a client whose file the panel did not issue, with the front
written by hand, goes through as well: a server that stood behind a `wstunnel` of its own keeps its clients
once the panel takes it over under the path they dial. A path made up for an endpoint is not to be guessed.
`v1`, which an endpoint of the releases before keeps, is the path every `wstunnel` dials unless told another,
so such a front answers whoever tries it until its path is changed; the clients that ask the hello follow the
new path by themselves. A websocket under a path no endpoint with `WebSocket` holds finds nothing (404). So
does one under a path two endpoints of the port were left sharing by a release before, until their paths
differ.

The panel counts the websockets it refuses to each address, because `wstunnel` asks again at once after every
refusal and without end. The first three refusals of an address in a row go out at once; from the fourth on each
answer waits five seconds, at most four answers of one address at a time. A websocket whose front does not answer
(502) is held from the first one, up to five seconds, and handed to the front again every half a second, so it goes
through as soon as the front is back. The journal gets a line when a row starts and a line when the waiting
begins, not a line a refusal. A row ends once the address has been silent for a minute.

An application of ours and an outbound of the panel still send `Authorization: AmneziaGeo <base64url of the
JSON of the token>` with the upgrade, for the panels of the releases before, which let no websocket in without
it. The panel takes the header off and does not read it.

On a host with systemd the front of an endpoint is the service `amneziageo-proxy@<name>`, with its arguments in
`/etc/amneziageo-server/proxy-<name>.env` and its whitelist in `proxy-<name>.yaml`. On a host without it, a
container among them, the panel runs `wstunnel` itself with the same arguments and starts it again three
seconds after it falls over. Turning `WebSocket proxy` off takes the front down and removes its files; the panel
starting over leaves a front whose files did not change alone.

A websocket the panel carries ends as the panel stops, so a stop does not wait for the tunnels inside it. The
client dials again and comes through once the panel answers.

When the front does not come up or another service holds the port of the services, adding, changing or turning on
the endpoint turns its `WebSocket proxy` off and answers `websocket-down` (409) with the reason and the number of
the endpoint; the form shows the reason under the flag. A front that falls over later, a port of the services the
host did not give and a port the firewall keeps closed are reported under [Settings → Diagnostics → Services](diagnostics.md#services).

An outbound of the `ws` kind proves its keys to the front of another AmneziaGeo server the same way, see
[outbounds.md](outbounds.md).

## The parts

| Where | Holds |
|---|---|
| `AmneziaGeo.Server.Core/Crypto/PeerToken.cs` | the token and the seal |
| `AmneziaGeo.Server.Awg/Config/ConfigServices.cs` | the port of the services and of the front |
| `AmneziaGeo.Server.Api/Services/ServiceServer.cs` | the ports and the fronts, laid whenever an endpoint changes |
| `AmneziaGeo.Server.Api/Services/ServiceDesk.cs` | hello, the measurement and the check of a websocket |
| `AmneziaGeo.Server.Api/Services/ServiceFeatures.cs` | the features |
| `AmneziaGeo.Server.Api/Services/DisconnectSignal.cs` | the signal to disconnect |
| `AmneziaGeo.Server.Api/Clients/ClientSignals.cs` | the clients the signal goes to and the ones that did not take it |
| `AmneziaGeo.Server.Api/Services/FrontRelay.cs` | the websocket handed to the front |
| `AmneziaGeo.Server.Routing/Proxy/ProxyHost.cs` | the files and the service of a front |
