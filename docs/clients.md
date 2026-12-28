# The clients

A client is one peer of an endpoint. The panel holds its keys, the addresses it carries inside the tunnel
and whether the endpoint takes it. The interface of the endpoint carries the same clients as peers, and the
interface file the host boots from carries them too.

## Moving a client

Open the existing client's settings, select the destination VPN interface and save.
Leave **Address** on **Auto** to keep compatible free addresses and allocate replacements in the
destination networks. An explicitly entered address must fit the destination and be available.

The client ID, keys, template, custom settings and subscription ID stay with the client. The subscription
returns the new endpoint and interface settings at the next update, including the new server key and
obfuscation. Existing subscription and configuration links keep working while their original HTTPS
listener is available. A connection to the old interface ends when its peer is removed. Explicit
interface filters in shared routing rules continue to apply to the interfaces named in those rules.

## Rights

| Route | Right |
|---|---|
| `GET /api/clients` | `state:read` |
| `GET /api/clients/{id}` | `state:read` |
| `GET /api/clients/draft` | `clients:write` |
| `GET /api/clients/{id}/config` | `clients:write` |
| `POST /api/clients` | `clients:write` |
| `POST /api/clients/apply` | `clients:write` |
| `POST /api/clients/import` | `clients:write` |
| `PUT /api/clients/{id}` | `clients:write` |
| `POST /api/clients/{id}/switch` | `clients:write` |
| `POST /api/clients/switch` | `clients:write` |
| `POST /api/clients/remove` | `clients:write` |
| `DELETE /api/clients/{id}` | `clients:write` |

The private key of a client is written out only to a caller that holds `clients:write`.

## The settings of a client

| Setting | Holds |
|---|---|
| Name | what the client is listed under, up to 64 characters, one of a kind in the whole panel whatever the case |
| Keys | the pair of the client and, when it carries one of its own, a preshared key |
| Addresses | one out of every range of the endpoint: not its network, broadcast or own address, and not one another client of the endpoint carries |
| On | whether the interface takes the client |
| Note | a line of your own, up to 255 characters |
| Subscription | the subscription that hands the client out, see [subscriptions.md](subscriptions.md) |
| Daily limit | how many bytes a day the client moves; empty for no limit, see [Traffic](#traffic) |
| Access to the client | what reaches the client from the tunnel: as the interface says, closed, the server alone, or the whole tunnel network, see [The way back](#the-way-back) |
| Allow the server to disconnect the tunnel | whether the panel tells the application to take the tunnel down when the client is turned off; on unless set otherwise, see [Turning a client off](#turning-a-client-off) |
| DNS | where the name servers of the file come from (`dnsMode`): `auto` as the template or the server pick, `routing` the resolver of the panel while the routing needs it, `panel` the resolver, `network` no `DNS` line, `own` servers of its own (`dns`), `endpoint` the name servers of the endpoint, see [dns.md](dns.md#the-name-servers-of-a-file) |

`GET /api/clients/draft` returns a client that is not saved yet: a fresh key pair, a subscription of its own and
a name no other client carries. It stands on the endpoint `?config=<id>` names; without it, on the default endpoint (see
[configs.md](configs.md#the-settings)), so the form of a new client has it chosen at once. It also carries
the first number free in every range of that endpoint, as an address out of each.

`POST /api/clients` fills in what the body leaves out: with no keys it makes a pair, with a private key alone it
works out the public one, with no address it takes the first free number of the endpoint, and with no `isEnabled`
it turns the client on. So a caller of its
own needs no more than `{ "name": "..." }`: a body without `configId`, or with 0, puts the client on the default
endpoint, and a body that names an endpoint the panel does not hold is answered with `unknown-config`. Clients are added, changed and imported one at a time: clients sent
at once without an address each take a free number of their own, and of clients sent at once with the same
address the first takes it and the others are answered with `client-address-taken`.

`PUT /api/clients/{id}` without `isEnabled` leaves the client on or off as it was: `true` turns it on and
`false` off. Without `dnsMode` and `dns` it keeps the name servers it picked.

The panel adds a client to the interface picked in its form, and the address is written as a number: the head
of every range comes from the interface and the number goes into each of them, so a client of an interface with
IPv6 takes the same number in both families. A client whose addresses do not come out of one number is edited as
a list.

## The way back

A client is reached back through the tunnel only as far as its access says. Closed means the tunnel starts
nothing towards it, the server alone means the panel and the host reach it while its neighbours do not, and
the whole tunnel network means every client of the endpoint reaches it as well. A client set to follow the
interface takes what the endpoint carries under `Access to the clients`, see [configs.md](configs.md), and
that is what a fresh client starts with; naming an access of its own outweighs the endpoint. The panel lays
this as
firewall rules of the endpoint, see [configs.md](configs.md): the address of a client that takes the whole
network goes into the set of the endpoint, and everything else aimed at the clients is dropped. Clients that
were already held when the panel took this on take the closed setting.

The endpoint names this access to a client of AmneziaGeo in its hello, see [services.md](services.md), but the
application does not read it yet: the device lets connections in from the tunnel only when it is told so on the
device, by `Allow incoming connections from the VPN network` in the settings of the configuration or by
`amneziageo config inbound <name> host` for the server alone and `network` for the whole tunnel network. The file
and the `vpn://` link carry none of it.

## Turning a client off

A client that is turned off leaves the interface, and its device is left with a tunnel nothing answers: the
application of AmneziaGeo holds such a tunnel up, so that nothing leaves the device past it, and a machine that
was reached through the tunnel stays out of reach. So the panel first tells the application to disconnect, see
[services.md](services.md), and takes the client off the interface after that. It does so on `POST
/api/clients/{id}/switch`, on `POST /api/clients/switch` and on a `PUT /api/clients/{id}` that turns the client
off.

The signal goes to a client that is on, on an endpoint that is on, while the panel sees the client connected; a
client that is not connected is sent nothing. The application of AmneziaGeo for Windows, Linux and Android takes
the signal and disconnects as on the word of its user: nothing raises the tunnel again until the user connects.
Another application, one of AmneziaGeo older than the signal among them, takes none and stays as it was.

The signal needs both sides to agree. `Allow the server to disconnect the tunnel` in the settings of a client is
`disconnect` of the client in the API, true unless a request says otherwise: with it off the hello offers the
application no signal and the panel sends none. The application carries a switch of the same name in the
settings of its configuration, shown while the panel leaves it the choice; an application that turned it off
says so in its hello, the panel keeps that as `disconnectRefused` of the client, which every answer that carries
the client names, and sends that client no signal. An edit of the client leaves `disconnectRefused` as it is.

A signal the application did not take is kept until the client is turned on again or removed, or the panel
starts over, and every answer that carries the client names it under `signal`, null otherwise:

| Field | Holds |
|---|---|
| `at` | when the signal was sent |
| `error` | `no-answer` nothing answered within three seconds, `refused` nothing listens on the port, `unreachable` the address was not reached, `bad-answer` what answered is not the application holding the keys of the client, `no-address` the client carries no address or key to reach it with |
| `message` | the same in words |

The clients page names such a client in its state column, under the time it was last online: "Signal not
delivered", with the reason and the time of the signal in the hint.

To send the signal again, turn the client on, wait until it is connected and turn it off.

| Setting | Holds |
|---|---|
| `Signal:Always` | whether the signal goes to a client the panel does not see connected as well; off by default |

## What the client is handed

`GET /api/clients/{id}/config` returns the file the client connects with: its private key, its addresses,
the name servers, the packet size and the obfuscation of the endpoint, and under `[Peer]` the public key of
the endpoint, the preshared key, the ranges the client routes into the tunnel, the address the endpoint
answers at and the keepalive. A client without a preshared key of its own takes the one of the endpoint.
A client with a template takes the ranges, the name servers, the packet size and the keepalive from the
template instead, and the defaults of the panel where the template names none, see [templates.md](templates.md).

The part `Routing` of the settings names the rules that name the client, each a link to the rule, and under `For
every client` the rules that name no client and come in on its interface or on any. A rule added there takes the
name of the client, a rule taken off drops it; a rule ruled to another interface carries a grey mark, and the last
client of a rule has no cross. An account without `routing:write` reads the part only. `POST /api/clients` and
`PUT /api/clients/{id}` take the rules in `rules`, the numbers of every rule that names the client after the
request; a request without the field leaves the rules as they are, a list that changes them needs
`routing:write` too (`forbidden`, 403) and is refused with `unknown-rule`, `rule-for-everyone` or
`rule-keeps-last` before anything is written. Removing a client takes its name off the rules, see
[rules.md](rules.md); the confirmation in the card footer lists the affected rules. The list of clients picks them by template next to the
interface, `Default` for the clients without one; the interface and the template of a row lead to their settings,
and so do `Open` under the interface and under the template in the settings of a client.
The obfuscation goes over whole: the junk sizes, the packet types with their spans, the special packets,
the header protection key, the padding and the timings, so a client of a 3.1 endpoint carries the same
lines the interface does.

The panel shows the same file as a QR code and hands it over as a file. The answer also carries `link`,
the same file as an Amnezia `vpn://` link: the JSON document Amnezia shares configurations in, packed with
zlib and written in base64url. The AmneziaGeo client reads it from a QR as well, the Amnezia application
takes it as a pasted key, and a long list of ranges takes far less room in it than in the file. The panel
draws a QR of the file and of the link, opens on the link when the file does not fit, and says so when
neither fits.

The file, the link and the subscription name a configuration by the template of the panel, **Config name template**
on the **Server** tab of **Settings**, `{HOST}-{INTERFACE}-{CLIENT}` when nothing is set. A template is text with
substitutions in braces, in any case: `{HOST}` the address of the endpoint, or the host the request reached the
panel at when the endpoint names none, `{INTERFACE}` the name of the endpoint, `{CLIENT}` the name of the client,
`{ID}` its number, `{PORT}` the port of the endpoint, `{NOTE}` the note of the client and `{DATE}` the day the client
was added, in UTC. A substitution that comes out empty takes the separator after it along (`-`, `_`, `.`, `|` or a
space), the name loses the separators at its ends, and a name nothing is left of is the moment the client was added
down to the millisecond, `2026-09-23-14-05-33-127`. The file takes the name with `\ / : * ? " < > |` turned into
`_`. A template with an unknown substitution is refused with `bad-name-template`, one longer than 128 characters with
`long-name-template`. `GET /api/panel/names` returns what the substitutions stand for with the first client and that
moment, and the page shows the name as the template is typed.

While the subscriptions are on, the answer carries `subscription` too, the address the client reads its
subscription at, and the window draws it as a third QR code, see [subscriptions.md](subscriptions.md).

An endpoint with no address of its own leaves the `Endpoint` line out, and a client that gets such a file
has nowhere to connect: name the address of the server in the settings of the endpoint first.

## What the host takes

The panel adds and changes the peers of the interface and takes off the ones it turned off or removed. A
peer it does not hold is left where it is, so a host that carries other peers keeps them; `POST
/api/clients/apply` lists them as stale.

The same clients go into the interface file, so a reboot does not lose them. The head of the file, up to the
first `[Peer]`, is kept as it is: addresses, port, obfuscation and the `PostUp` lines that raise the NAT stay
with the host.

| Setting | Holds |
|---|---|
| `Endpoints:Directory` | where the interface files live, `/etc/amnezia/amneziawg` by default |
| `Endpoints:KeepFile` | whether the clients are written into the file at all |

Reading and writing an interface needs `CAP_NET_ADMIN`: under an account without it the panel keeps the
clients and the file, and says the interface refused.

## Taking the clients a host already carries

```
AmneziaGeo.Server.Cli import endpoint /etc/amnezia/amneziawg/awg1.conf --host bor.sytes.net
AmneziaGeo.Server.Cli import peers /etc/amnezia/amneziawg/awg1.conf --endpoint awg1
AmneziaGeo.Server.Cli import clients /root/awg-clients.json --v6 fdcc:ad94:bacf:61a5::cafe
```

`import endpoint` reads the interface file into an endpoint, keys and obfuscation included, and names the
address clients reach it at. `import peers` reads the peers of the same file: names come from the comments
above them, and private keys are not there, so such a client is managed but not handed a file. `import
clients` reads the file a host keeps its clients in, private keys included; `--v6` adds an address of the
second family to every client, the way the host builds it out of the last number of the first one.

A client whose public key the panel already holds is passed over, so an import runs twice without doubling.
A name another client already carries gets a number after it (`milena-2`), and the import says so. The
addresses are taken as the host has them, without the range checks the panel makes. Every client taken gets a
subscription of its own.

Over HTTP the same import takes the text instead of the file. `POST /api/clients/import` takes `{ configId, text,
prefix }`: the text is either an interface file, whose peers become clients, or the file a host keeps its clients in,
read from the part named after the endpoint or from its only part, with `prefix` doing what `--v6` does. It answers
with how many clients it took (`taken`), how many it passed over as already held (`held`), which ones it took under
another name (`renamed`) and which ones it refused with the code (`refused`), and puts the endpoint on the host
once. A text with no client of the endpoint is refused as `bad-client-import`. The page of the clients carries no
button for it: clients come in through this route or through the utility, and the panel itself reads only the
interface file, in the form of a new interface, see [configs.md](configs.md#taking-an-interface-file).

## When something is refused

| Code | Means |
|---|---|
| `bad-client-name` | the name is empty, too long or takes letters the rules do not |
| `bad-client-key` | the pair of the client is not 32 bytes in base64 |
| `bad-client-preshared` | the preshared key is not 32 bytes in base64 |
| `bad-client-address` | the client carries no address, too many, one that is not a single address or two in one range |
| `bad-client-import` | the text carries neither peers of an interface file nor clients of the endpoint in the file a host keeps them in |
| `client-address-outside` | an address lies outside the ranges of the endpoint |
| `client-address-reserved` | an address is the network, the broadcast or the address of the endpoint |
| `client-name-taken` | another client already carries this name, whatever the case |
| `client-key-taken` | another client already carries this public key |
| `tunnel-address-conflict` | the requested client range contains a linked server’s local tunnel address |
| `client-address-taken` | another client of the endpoint already carries this address |
| `bad-client-subscription` | the subscription takes letters the rules do not or is longer than 64 characters |
| `bad-client-limit` | the daily limit is negative or larger than 2^50 bytes |
| `bad-client-dns` | the name servers are none of `auto`, `panel` and `own`, one is not an address, or `own` lists none |
| `unknown-client` | the panel holds no client under this number |
| `unknown-config` | the panel holds no endpoint under this number |

## Many clients at once

`POST /api/clients/switch` takes `{ ids, on }` and `POST /api/clients/remove` takes `{ ids }`. Each client is
turned on, off or removed the same way one at a time is, and every endpoint the clients stand on is put on the
host once. The answer is `{ done, failed, unsynced }`: the numbers that went through, the ones refused with the
`code` and `message` of the refusal, and the endpoints that did not take the change with the reason. In the list
of the panel the first column chooses the clients, and a bar over the list then counts them and carries turning
them on, off and their removal.

## What the panel shows

`Clients` carries two tabs: `Configs`, the clients themselves, and `Templates`, see [templates.md](templates.md).
A client opens on two tabs of its own: `Export`, the QR codes of its file, its link and its subscription with
copying and downloading, and `Settings`, its form, for a holder of `clients:write`. A panel served over plain HTTP
copies the text all the same; a QR code is copied as a picture only over HTTPS or from `localhost`, where the
browser allows it, and the button is not shown elsewhere.

The tab `Configs` lists the clients of every endpoint or of one, with the addresses they carry, whether they are
online, how fast they move bytes now, what they made today and when they last completed a handshake. A client
the interface does not carry is marked as such, so a panel that lost `CAP_NET_ADMIN` or an interface that is
down is seen at once. The list reads the host every 2 seconds.

## Traffic

The panel reads the counters of every peer each 2 seconds. What a counter grew by since the reading before is
the traffic of the client, and that growth over the 2 seconds is its speed. A counter starts over when the peer
or the interface is laid anew; a counter below the one read last is counted whole. The traffic of the day goes
into the database every 30 seconds and when the panel stops, together with the counters read last, so what the
peers moved while the panel was down is counted once it is back.

The day is the day of the clock of the host: at midnight of its time zone the traffic of every client starts
from nothing.

A client is online when its peer sent anything, keepalives included, within the time its interface counts a
client online (see [devices.md](devices.md)), or, with the guard off, when its last handshake is younger than 3
minutes.

**Daily limit** is the most a client moves in a day, both ways together. Once the traffic of the day reaches
it, the panel takes the peer of the client off the interface and out of the interface file, and the list says
the limit is used up. At midnight, or once the limit is raised or cleared, the panel lays it back. The counters
are read every 2 seconds, so a client going at full speed passes the limit by what it moves in that time.

`GET /api/clients` carries the traffic in `state`: `rxRate` and `txRate`, bytes a second taken from and given
to the client; `todayRx` and `todayTx`, what the client made today; `used`, the two added up; `isSpent`,
whether `used` reached the limit. The limit is `dailyLimit` in bytes, 0 for none.
