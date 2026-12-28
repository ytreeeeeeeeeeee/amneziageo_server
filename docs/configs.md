# The configurations of the server

`Configurations` holds the server endpoints of AmneziaWG: the port clients come to, the keys, the
addresses the interface carries and the whole obfuscation of the 3.1 profile. The panel keeps the
intent in SQLite; the kernel is the fact, and the two are brought together separately.

An endpoint holds every setting of its own: the name, the address clients reach it at, the port, the range it
carries, the name servers and the ranges its clients route into the tunnel, the packet size, the keepalive, the
silence after which a device counts as gone, the ranges kept away from clients, what its clients take from the
tunnel, the masquerade, the open port, the keys and the whole obfuscation. A client template changes what the
file of a client takes, see [templates.md](templates.md).

The part `Clients` of the settings starts with the clients of the endpoint, each a link to the client, and `New
client` opens the form of a new client on the endpoint. They are not added or taken off there: the endpoint of a
client does not change after it is added. The number of clients in the list leads to the list of those clients,
and the removal prompt in the form footer lists the affected clients and rules. Review them before confirming.
Cancel to keep the interface and return to the same form.

The part `Routing` names the rules that match by the interface and, under `For any interface`, the rules that name
none; a rule is added and taken off there the way the settings of a client do it, see [clients.md](clients.md).
`POST /api/configs` and `PUT /api/configs/{id}` take the rules in `rules` the same way. Removing an interface takes
its name and the names of its clients off the rules, see [rules.md](rules.md).

## Plain WireGuard

Create a separate endpoint with its own UDP port for clients that do not support AmneziaWG. In
`Obfuscation`, turn off `AmneziaWG`. Its settings are hidden and the saved configuration has no
obfuscation parameters, including packet types, special packets, padding and timing overrides.
Turning it back on before saving restores the draft settings. Enabling AmneziaWG on an existing
plain endpoint loads fresh AmneziaWG defaults. Enabling it fills empty timing overrides and generates
a missing header protection key. A key already in the draft is preserved. The endpoint port, addresses
and WireGuard keys are preserved. Adding header protection changes the standard MTU from 1420 to 1400;
custom MTU values remain unchanged.
Save the endpoint and enable it as usual.

New endpoints have AmneziaWG enabled. Existing endpoints and imported files retain their protocol:
fully plain configurations open with the switch off, while configurations with AmneziaWG parameters
open with it on. Both protocols encrypt VPN traffic; this switch controls AmneziaWG obfuscation.

An endpoint with all obfuscation settings empty or zero uses the standard WireGuard packet types
1–4. Partly cleared packet types are rejected. Existing AmneziaWG endpoints retain their settings;
changing an endpoint to plain WireGuard also requires updating its clients.

Plain WireGuard has no AmneziaWG traffic obfuscation and can be recognized or blocked by DPI. The
usual routing, NAT and firewall settings apply to this endpoint as well.

The client export includes a `wireguard://` link and QR code for Happ when the endpoint is plain
and the client has no effective preshared key. Create a separate client and clear its `Preshared
key` field for this format; the endpoint preshared key must also be empty. This does not change
the keys of existing clients. A client that needs a preshared key can still use the standard `.conf`
export or its AmneziaGeo `vpn://` link. See [clients.md](clients.md).

## Rights

| Route | Right |
|---|---|
| `GET /api/configs` | `state:read` |
| `GET /api/configs/{id}` | `state:read` |
| `GET /api/configs/draft?name=` | `interfaces:write` |
| `POST /api/configs/keys` | `interfaces:write` |
| `POST /api/configs/cps/{profile}` | `interfaces:write` |
| `POST /api/configs/preshared` | `interfaces:write` |
| `POST /api/configs/import` | `interfaces:write` |
| `POST /api/configs` | `interfaces:write` |
| `PUT /api/configs/{id}` | `interfaces:write` |
| `POST /api/configs/{id}/open` | `interfaces:write` |
| `POST /api/configs/{id}/default` | `interfaces:write` |
| `POST /api/configs/apply` | `interfaces:write` |
| `POST /api/configs/{id}/apply` | `interfaces:write` |
| `DELETE /api/configs/{id}` | `interfaces:write` |

Reading gives the public key to everyone who may read the state. The private key, the preshared key and
the header protection key go only to a caller that holds `interfaces:write`; to anyone else they come
back as null or empty.

## The settings

| Setting | Holds |
|---|---|
| Name | the name of the interface, up to 15 characters |
| Host | the address or the host name clients come to, which the files of the clients carry as `Endpoint`; an endpoint that is turned on is not saved or turned on without it, one that stays off may go without |
| Port | the UDP port the endpoint listens on; the form names it under the field when the firewall of the host closes it, with a button that opens it where the panel may change the firewall, see [firewall.md](firewall.md) |
| Services port | the TCP port hello, the measurement and the websocket answer on, empty for the number of the UDP port, see [services.md](services.md); named under the field the same way when the firewall closes it, with the same button |
| WebSocket proxy | whether the endpoint takes the tunnel inside a websocket on the port of its services; when it does not start, the panel turns it off and says why |
| MTU | the packet size clients take, 0 leaves it to the system |
| Interface address | the address ranges the interface carries |
| Closed to clients | the ranges clients of the endpoint are not let into |
| Raise the interface | whether the panel puts the endpoint on the host |
| Default | the endpoint a new client goes on when no endpoint is named: the draft of a new client, `POST /api/clients` without `configId`. Exactly one carries it: the first endpoint takes it by itself, an endpoint added or saved with `isDefault: true` or made the default by `POST /api/configs/{id}/default` or `amneziageo-server endpoint default <name>` takes it from the others, a removed one hands it to the next by number; `isDefault: false` in a save does not take it off. The migration `AddConfigDefault` marks the endpoint with the lowest number on a panel that had none |
| Update required | whether the clients take a newer file of the endpoint without asking: the hello carries `update` with `required`, and an application that holds a file of this endpoint reads it again, replaces it and tells the user, without asking, see [services.md](services.md) |
| NAT for clients | whether what clients send out is masqueraded behind the address of the host |
| Open the port in the firewall | whether the panel holds the port of the endpoint open in the firewall of the host, together with both ways through its interface; set it in item 23 of the menu of the server or with `amneziageo-server-cli endpoint open\|close`, or turn it on by `Open` next to a closed port of the form or of the list, `POST /api/configs/{id}/open`, and `Open on save` for a new port; the form carries no switch for it and a save keeps it; a save that moves a port held open asks whether the old port stays open, `keep`, see [firewall.md](firewall.md) |
| Access to the clients | what reaches the clients of the endpoint from the tunnel unless a client names it itself: closed, the server alone, or the whole tunnel network, see [clients.md](clients.md) |
| AllowedIPs | the ranges a client sends through the tunnel |
| DNS | the name servers of the endpoint: the clients get them where the server, their template or they pick `endpoint`, and where the resolver of the panel is picked and does not answer them; the choice itself is on the `DNS` page, see [dns.md](dns.md#the-name-servers-of-a-file) |
| Keepalive | how often a client sends an empty packet, in seconds |
| Client online for | how many seconds after its last packet, the keepalive included, a client counts as online: 60 by default, 10 to 3600 and not under two keepalive intervals; the online state in the list of clients and the guard go by it, see [devices.md](devices.md) |
| Private key | the key of the interface, the public one is counted from it |
| Preshared key | the key added to the handshake, empty when the endpoint carries none |
| Jc, Jmin, Jmax | the junk packets before a handshake and their sizes |
| S1 to S4 | the junk prepended to the four packet kinds |
| H1 to H4 | the type of the four packet kinds, one number or a span like `194488238-194553774` |
| Signature packet profile | selects the packets sent before an AmneziaWG handshake |
| Header protection key | the key the packet header is hidden with, 32 bytes in base64; a fresh AWG endpoint draws its own, clients need AmneziaWG 3.1 |
| Content padding | the padding added to the content of a transport packet, in bytes |
| Rekey after, Rekey timeout, Reject after, Keepalive timeout, Handshake attempts | the timings of the session, each one number or a span |
| Random trailers, Disable cookies | the two switches of the 3.1 profile |

Every span takes one number or two separated by a dash; the kernel picks a value out of it. An empty
setting leaves the kernel its own default, and the client takes the same lines the interface carries.

## Signature packet profiles

Open **Obfuscation → Signature packet profile** on an AmneziaWG interface or a linked
AmneziaWG server. The selected profile controls the packets sent before a handshake.

| Choice | Effect |
|---|---|
| **Do not use** | Clears `I1` through `I5`. |
| **QUIC** | Generates a QUIC Initial signature. This is the default for new AmneziaWG interfaces. |
| **STUN** | Uses a STUN Binding request signature. |
| **SIP/UDP** | Uses a SIP OPTIONS signature with fresh transaction identifiers. |
| **DNS** | Uses a DNS query signature. The DNS servers configured for the tunnel stay the same. |
| **Custom** | Lets you edit `I1` through `I5` individually. |

Each preset fills `I1` and clears `I2` through `I5`. DNS and STUN use a random-byte tag
to generate a transaction ID each time the packet is sent. The packet goes to the VPN
endpoint. No separate DNS, STUN or SIP service is required.

If you switch from **Custom** to a preset and back before saving, the panel restores
your manual entries. It also keeps the previous sequence if generation fails. Existing and imported
configurations with packets and no saved profile open as **Custom** with their
values. Choosing a profile leaves the remaining obfuscation settings, keys and MTU
unchanged.

The API returns the `I1` description for `POST /api/configs/cps/{profile}`. Use
`quic`, `stun`, `sip` or `dns` for `{profile}`. Save the interface to apply the choice.

The QUIC profile emits a 1200-byte UDP datagram before the AmneziaWG handshake.
It does not establish a QUIC session. Its size is separate from the MTU inside
the tunnel. A path that cannot carry the datagram without fragmentation may
require a site-specific custom profile.

After saving changes to an interface, update the client profile from its
subscription or import a new export. The client file and the application link
carry the original `I1`–`I5` parameters.

## A fresh configuration

`GET /api/configs/draft` answers with settings that already hold together: port 51820 or the first one
above it that nothing listens on, a suggested private IPv4 /24, MTU 1400, keepalive 25, DNS `1.1.1.1` and `1.0.0.1`,
AllowedIPs `0.0.0.0/0` and `::/0`, a fresh pair of keys and an obfuscation with Jc 1,
Jmin 50, Jmax 1000, S1 to S3 from 15 to 149, S4 from 12 to 20, H1 to H4 from 5 up, all four different,
and a header protection key of 32 bytes in base64. The smaller MTU leaves room for the hidden header and
the transport junk in one datagram over IPv6; an obfuscation without the key keeps MTU 1420. The panel offers
the first free name of the `awgN` shape and the TCP port the endpoints already serve on, 0 when there are
none, see [services.md](services.md).

New AWG endpoints show the engine's baseline settings explicitly: content padding `0`, rekey after
`120` seconds, rekey timeout `5` seconds, reject after `180` seconds, keepalive timeout `10` seconds,
and `18` handshake attempts. These timings match the
[pinned kernel defaults](https://github.com/bor-project/amneziawg-linux-kernel-module/blob/4569c4c67f3a57414969260cafbbd04694fbaae0/src/messages.h).

New AWG endpoints also generate a QUIC Initial CPS signature in `I1`, with fresh connection identifiers,
ClientHello values and a `ya.ru` server name. Its static prefix carries the ClientHello; a random-byte
tag fills the remainder of the 1200-byte signature packet. `I2`–`I5` stay empty. The name belongs to the
signature and does not cause a request to that site. Signature packets imitate a protocol prefix;
they do not establish a QUIC session.
New profiles send one junk packet before each handshake initiation. Existing and imported junk
counts and signature packets are preserved, including an absent `I1`; generating a header protection
key does not replace them. Enabling AWG on a plain draft uses the fresh signature. No migration rewrites
the saved profiles.

CPS descriptions in `I1`–`I5` accept up to 8192 characters and 512 tags each. The decoded packet is limited
to the IPv4 UDP payload maximum of 65507 bytes; this is not the path MTU, which a custom signature must
also fit. Static `<b 0xHEX>`, random `<r N>`, `<rc N>`, `<rd N>`, timestamp `<t>` and the kernel's counter
`<c>` tags are checked before saving. Odd or invalid hex, unknown tags, negative sizes and oversized sums
are refused. A static 1200-byte packet takes 2406 CPS characters and is accepted without truncation.

Generating a header protection key in an interface or outbound draft also repairs `S1`–`S4` to the
allowed `12`–`1280` byte range and keeps initiation and response packet lengths different. It fills
empty padding and timing overrides with the baseline values above, preserving explicit values and
ranges. Compatible sizes, packet types, signature packets and flags are preserved. Manual key entry
and clearing remain available and the server still validates the submitted settings. Opening a saved
configuration does not change it; generated values reach storage only on Save, and Cancel discards them.
The standard MTU also changes from 1420 to 1400 when the first header protection key is generated;
an existing key and custom MTU values preserve the current MTU.

The host of the draft is the one another endpoint names, else the domain of the certificate of the panel or the
first of its names, else the host the request came to when clients from outside reach it by that name or address,
else a public IPv4 of the host; it is empty when none of them holds, and the form asks for it.

The draft is never written down; it reaches the database only when the endpoint is added.

## Taking an interface file

`POST /api/configs/import` takes `{ name, text }`, the interface file of a host, and answers with an endpoint that
is not saved yet: the private key, the addresses, the port, the packet size and the obfuscation come from the file,
the rest from the defaults. The form of a new interface reads it under `Interface file`, and saving it is the
ordinary `POST /api/configs`, so the checks and the raise on the host are the same; a script sends the answer on to
`POST /api/configs` as it is. The peers of the same file become clients through `POST /api/clients/import`, see
[clients.md](clients.md).

## What is refused

A refusal comes back as `{ error, message }`. The code names the setting behind it, and the panel turns
the code into a phrase of its own language.

| Code | Behind it |
|---|---|
| `bad-interface-name` | the name is empty, exceeds 15 UTF-8 bytes, is `.`/`..`, or contains whitespace, control characters, `/`, `:`, `,`, `"`, `\`, `*` or `%` |
| `bad-host` | the host is neither an address nor a host name, or longer than 255 characters |
| `host-needed` | an endpoint that is turned on names no host, when it is added, changed or turned on |
| `bad-port` | the port is outside 1 to 65535 |
| `bad-address` | the interface carries no range, or one of them is not a range |
| `bad-allowed` | the client is given no range, or one of them is not a range |
| `bad-dns` | a name server is not an address, or `own` lists none |
| `bad-dns-mode` | the name servers are none of `auto`, `panel` and `own` |
| `bad-mtu` | the packet size is neither 0 nor between 576 and 9000 |
| `bad-keepalive` | the keepalive is outside 0 to 65535 |
| `bad-key` | the private key is not 32 bytes in base64 |
| `bad-preshared` | the preshared key is not 32 bytes in base64 |
| `bad-junk` | a junk size is outside 0 to 1280, the shortest is above the longest, or S1 plus 56 equals S2 |
| `bad-type` | a packet type is below 5, is neither a number nor a span, or two of the four overlap |
| `bad-special` | a CPS description exceeds 8192 characters or 512 tags, has invalid tags, or describes more than 65507 bytes |
| `bad-span` | a timing is neither a number nor a span of two |
| `bad-blocked` | a range closed to clients is not an address range |
| `bad-header-key` | the header protection key is not 32 bytes in base64 |
| `bad-header-junk` | a header protection key comes with S1, S2, S3 or S4 below 12, which the kernel refuses |
| `name-taken` | the panel already carries an endpoint under this name |
| `port-busy` | another process holds the UDP port |
| `udp-identity-taken` | enabled interfaces sharing a UDP port must use different server keys |
| `config-subnet-overlap` | a new IPv4 range overlaps a range on another enabled interface |
| `tunnel-address-conflict` | a linked VPN tunnel address conflicts with a local interface address or a client range |
| `bad-services-port` | the port of the services is outside 1 to 65535 |
| `bad-websocket-path` | the path of the websocket takes letters the rules do not, see [services.md](services.md) |
| `websocket-path-taken` | the websocket comes under the very path the panel or the subscriptions answer under on its TCP port |
| `unknown-config` | there is no endpoint under this number |
| `bad-import` | the interface file carries no private key, or nothing at all |
| `firewall-refused` | the firewall of the host refused to hold the ports open, answered with 409 by `POST /api/configs/{id}/open`; the endpoint keeps the switch on |

`S1 + 56 == S2` is refused because it makes an initiation and a response the same size.

## Choosing a tunnel address

The draft checks all configured interfaces, including disabled ones. It tries `10.8.0.1/24`,
`10.8.1.1/24` and the remaining /24s in `10.8.0.0/16`, then the rest of `10.0.0.0/8`,
`172.16.0.0/12` and `192.168.0.0/16`. If none fits, the address list is empty.
Check the suggestion against the host's LAN and any routes outside the panel.

When you create or enable an interface, or add an IPv4 range to an enabled interface, the API rejects
overlap with another enabled interface. For example, `10.8.0.129/25` overlaps `10.8.0.1/24` even though
the two addresses differ. A completed handshake can still leave replies going to the wrong interface.
Existing conflicts appear in `subnetOverlap`. An edit that leaves the conflicting address unchanged
does not by itself introduce a new overlap.

A linked VPN tunnel also needs its own address. Its local tunnel IP cannot equal the address of an
enabled interface or fall within the range assigned to an enabled client on an enabled interface.
Re-enabling an interface checks its enabled clients as well. Check both IPv4 and IPv6 assignments.

For either conflict, the interface API returns HTTP 409 with `error`, `message` and a `conflict`
object containing `name`, `range`, `otherName` and `otherRange`. Change the conflicting assignment,
review any client addresses and DNS settings affected by the change, then save again.

## Adding IPv6 to existing clients

Saving an interface with an IPv6 range assigns a missing individual IPv6 address to each existing client.
IPv4 addresses, existing individual IPv6 addresses, keys, client identifiers and subscription URLs are retained.
Allocation reserves the interface address and every client's address, including disabled clients. Repeating
an unchanged allocation preserves the addresses and their update timestamps.

The change preview includes the projected client addresses. Choosing `Later` keeps the active interface and
client addresses unchanged until the pending change is applied. Applying the change saves the interface and
its clients in one transaction; the next export, subscription and hello use the updated configurations and
revisions. Existing custom `AllowedIPs` remain unchanged.

If the range cannot accommodate all clients, the whole change is refused with `client-ipv6-unavailable`.
Exceeding the four-address client limit is refused with `client-ipv6-address-limit`; existing duplicate or
reserved addresses must be corrected before applying the change. No subset of clients is saved on failure.

`POST /api/configs/{id}/apply` also fills missing client IPv6 addresses on an interface that already has IPv6.
`POST /api/configs/apply` does this for every interface, checking every allocation before saving any of them.
These actions update the stored client configurations before applying their peers to the host. New clients
and edits of old client drafts also receive missing IPv6 addresses from the current interface ranges.

## What the host takes

An endpoint that is turned on is put on the host whole: the interface is added when the host carries none,
the private key, the port and the obfuscation go into the kernel, the address ranges are laid on the
interface and it is brought up at the packet size the endpoint names. Turning an endpoint off takes its
interface off the host, and so does removing it.

The rules travel in the `inet amneziageo_in` table, rewritten whenever an endpoint changes:

| Rule | What it does |
|---|---|
| `ip saddr <range> oifname "<uplink>" masquerade` | sends clients out behind the address of the host |
| `ct state established,related accept` | lets the answers to what a client sent back in |
| `oifname "<endpoint>" ip daddr @in<id>v4 accept` | lets the tunnel reach the clients that take it |
| `oifname "<endpoint>" drop` | holds everything else off the clients of the endpoint |
| `iifname "<endpoint>" ip daddr <closed range> reject` | keeps clients out of the ranges the endpoint closes |

The sets `in<id>v4` and `in<id>v6` carry the addresses of the clients whose access is the whole tunnel
network, see [clients.md](clients.md). A client that leaves the choice to the endpoint takes what the endpoint
says; a client that takes nothing from the tunnel is in no set, so `drop` holds the other clients off it.

Both families travel the same way, and the host is told to pass packets between interfaces in both of them:
`net.ipv4.ip_forward` and `net.ipv6.conf.all.forwarding` are set on every raise, so a host that was rebooted
carries them again as soon as the server starts.
`POST /api/configs/{id}/apply` puts one endpoint on the host again with its clients, `POST /api/configs/apply`
all of them. Turning an endpoint on and changing it lay its clients the same way, so an interface the panel
raises anew, under a new name too, never stands without its peers. Every endpoint is raised once more when the
server starts, before the clients are laid on top. An interface that is already up keeps its peers and the
addresses it carries: only the addresses that differ are changed. An interface whose obfuscation differs from
that of the endpoint is laid anew, as the kernel takes no field of the obfuscation away and refuses some changes
of it in place; its clients go back on top and shake hands again.

The panel looks at the interfaces of the endpoints that are on in the round that looks at those of the
outbounds: after the kernel tells of a change of the interfaces of the host, and every five seconds when it does
not hear the kernel. One that was brought down behind its back is brought up again with what it carries; one
that is gone altogether is laid again with its keys, its addresses and its clients, and the rules of the
endpoints and the routing follow. The log says `the interface of the endpoint '<name>' was gone and is laid
again with <n> clients` or `the interface of the endpoint '<name>' was down and is up again`; a host that keeps
refusing is named once with its reason, until the reason changes, and the interface it refused is tried again
once a minute, or at once when the endpoints change. A change of the endpoints through the panel
and this round take turns, so an endpoint that was just turned off is not raised again behind the change.

## The keys

The pair is made by `AmneziaGeo.Server.Core/Crypto/Curve25519.cs`, a X25519 of our own checked against
the vectors of RFC 7748. The public key is never taken from the caller: the store counts it from the
private one on every write, so the pair in the database always belongs together. The preshared key is
32 bytes of `RandomNumberGenerator`, and the panel asks for it by the button beside the field.

## The parts

| Where | Holds |
|---|---|
| `AmneziaGeo.Server.Core/Crypto/Curve25519.cs` | the keys |
| `AmneziaGeo.Server.Awg/Config/ServerConfig.cs` | the settings and the obfuscation |
| `AmneziaGeo.Server.Awg/Config/ConfigDefaults.cs` | a fresh configuration |
| `AmneziaGeo.Server.Awg/Config/ConfigRules.cs` | what is refused and under which code |
| `AmneziaGeo.Server.Awg/Config/ConfigDevice.cs` | the settings turned into a kernel update |
| `AmneziaGeo.Server.Dal/ConfigStore.cs` | the database side |
| `AmneziaGeo.Server.Api/Configs/ConfigEndpoints.cs` | the routes |
| `amneziageo-web/src/pages/Configs.tsx` | the page |
| `amneziageo-web/src/components/ConfigForm.tsx` | the form |

## Names after import

A new interface uses the first imported address as its suggested name. A linked server uses its imported endpoint host. IPv6 separators become hyphens; long names are shortened within 15 UTF-8 bytes with a deterministic suffix. Existing interface, linked-server and balancer names are excluded from automatic suggestions. A manually edited name, including an existing record's name, is preserved across import.

Names remain Linux interface names. Uppercase, leading digits, dots and Unicode are accepted within the byte limit. Whitespace and `/`/`:` are incompatible with interface names; commas delimit stored name lists; quotes/backslashes are incompatible with existing text consumers; `*` affects nft interface matching and `%` requests kernel name allocation. Legacy proxy unit/file names and UDP firewall table names use an ASCII identity for extended names. Existing names and legacy identities remain unchanged.

## Automatic IPv6

The new-interface draft checks the host IPv6 path and adds a private `fd...::1/64` tunnel subnet when it is available. The subnet is selected outside other interface and host-route subnets. The automatic marker `ipv6AutoAddress` is stored with the interface. Existing installations receive an empty marker: their addresses are treated as manual and remain unchanged.

`POST /api/configs/ipv6` checks the current path and returns updated draft addresses. It does not save settings, change routes, enable forwarding or restart a tunnel. The form's **Refresh IPv6** button applies this result only when the user has not edited or imported addresses during the request. Opening an existing interface does not rewrite addresses. A successful check retains an existing automatic subnet; loss of connectivity removes only the marked address. Manual IPv6 addresses, IPv4, keys and custom AllowedIPs are preserved. A failure of the check itself returns an error and retains the draft.

The probe uses a global IPv6 source, an IPv6 route through the uplink used by the current NAT rules, and a TCP connection to either of two fixed IPv6 DNS-provider addresses on port 443. The overall limit is three seconds. An IPv6 uplink different from the IPv4 uplink is reported separately: the current NAT implementation uses one uplink for both families. The check does not establish availability through every configured routing outbound or guarantee reachability of every internet destination.

Saving uses the normal client-change preview and **Apply now / Later** flow. Clients receive addresses in a newly added subnet. If the former automatic subnet is removed or replaced, client addresses within that old subnet are retired; manual addresses outside it and all credentials remain. Deferred changes keep the active interface and clients unchanged until application. Existing full-tunnel `::/0` routes are retained to preserve the previous IPv6 leak-prevention behavior.
