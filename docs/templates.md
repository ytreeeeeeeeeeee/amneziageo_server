# Templates

A client template carries the values of a client file that are not the own of one client, and a client points
at it instead of keeping a copy: changing a template changes every client that takes it, and the subscription of
a client hands out the new file at once, because the file is built when it is asked for.

A fresh database starts with the built-in Default configuration. A template no client takes can be removed, a
template a client takes is refused with `template-in-use` (409).

The panel holds the templates in the tab `Templates` of `Clients`, next to the tab `Configs` with the clients
themselves. The list starts with the row `Default` for the clients without a template and names each template and
how many clients take it; the number leads to the list of those clients, the name and the menu of the row lead into
the settings, where the template is changed and removed. The settings name the clients of the template under
`Clients`, each a link to the client: a client added there leaves the template it took, with that template named
beside it among the offers, and a client taken off is left without a template; both are kept by `Save` with the rest
of the settings. The page `Default` names the clients without a template and takes others in, which takes their
templates off; a client leaves it only for a template, in the settings of that template. The settings of a client
carry the choice of its template and a link to it.

## Default configuration

The Default row serves clients without a selected template. Its settings can be edited through the same form
as a custom template; its name is fixed. Reset to defaults asks for confirmation and restores inheritance from
the interface without removing clients, keys, assignments or custom templates. A custom template takes precedence
over Default. A client can override the proxy list on either template.

A fresh installation shows only Default. Further configurations are created by the user. Upgrades preserve all
existing custom templates, including a previously seeded template named `default`, and keep the old inherited
behavior until Default is edited.

`GET /api/templates/default` reads the settings, `PUT /api/templates/default` saves them and
`POST /api/templates/default/reset` restores factory inheritance. The existing `/api/templates/defaults` endpoint
continues to report factory placeholders. `template list` includes Default; `template reset-default` resets it.

## Proxy order

The template stores ordered `proxyIds`. Enable `proxyFailover` to send eligible
proxies with the exported configuration and mark the v2 hello offer as automatic.
With this switch off, clients inheriting the template receive a catalog via hello.
The user controls proxy use on the device.

On a client update, omitting `proxyIds` keeps the existing choice. Set it to
`null` to inherit the template again. An array replaces the whole list and enables
automatic publication for this client. An empty array suppresses all template
entries. See [proxy selection and availability](transport-proxies.md#selection-and-availability).

## What a template names

A template names what the file of a client takes in place of the settings of its interface: the ranges the
client routes into the tunnel (`AllowedIPs`), the name servers, the packet size and the keepalive. A field the
template leaves empty takes the default of the panel: `0.0.0.0/0`, and `::/0` too for a client with an IPv6
address, the name servers `1.1.1.1` and `1.0.0.1`, the packet size 1420 and the keepalive 25. A client without a
template keeps the settings of its interface. The keys, the address of the client, the endpoint and the
obfuscation always come from the interface: they have to match the server.

A template names the routing presets its clients are handed, in the order they get them, see
[Routing presets](#routing-presets).
With `Server lists only` the application of a client routes the configuration by those presets alone.

## Where the ranges come from

A template accepts individual addresses and networks as well as domains and geo categories.

| Entry | Written as | Gives |
|---|---|---|
| GeoIP | `geoip:ru` | the ranges the geo databases carry for the country |
| GeoSite | `geosite:youtube` | the addresses the names of the category resolve to |
| Network | `cidr:10.0.0.0/8` | itself |
| Address | `cidr:1.2.3.4` | itself |
| Domain | `domain:example.com` | the addresses the name resolves to |

A network, address or domain can be added by pressing Enter, using Add in the input, or selecting a suggestion.
A link contributes its host. The server queries both address families for domains and exact GeoSite names.
Keywords and expressions have no address of their own. Each pass looks up at most 4000 names within a minute,
including one retry for failed queries when saving or refreshing a template. A name with no current or saved addresses
counts as missing. The panel omits addresses unsuitable for tunnel traffic, including the machine
itself (`127.0.0.0/8`, `::1`), no address at all (`0.0.0.0/8`, `::`), a link-local or group address, the block from
`240.0.0.0` and the broadcast. A name that answers with nothing else counts as not found. A private address stays,
since a name of an inner resolver may lead to a host behind the server.

**DNS for geo rules and domains** selects the resolver used to build the static `AllowedIPs` list.
**Follow routing** uses the server's routing rules and is the default for existing templates.
The other choices use the system DNS of this server, the DNS of an available linked server through its tunnel,
Google, Cloudflare, or manually entered DNS endpoints. Each domain or GeoSite row can inherit the template's
choice or override it. Address, network and GeoIP rows require no DNS queries. The DNS field in the network
section of the template controls the client's DNS.

What the entries give is folded into the fewest ranges that cover it and kept with the template, together with
the entries that gave nothing and the time of the pass. This is what goes into `AllowedIPs` of every client of
the template; when nothing came out, the default ranges go instead.

A name server of the file inside the network of the interface, the resolver of the panel among them, answers only
through the tunnel: when the ranges leave it out, it is added to `AllowedIPs` as a single address.

The panel recalculates the list when you save the template, when you select `Refresh` in the routing section
(`POST /api/templates/{id}/refresh`), once a day and after a geo database update.

The panel saves DNS answers separately for each name, DNS choice and address family. If some queries fail,
the panel publishes successful changes and keeps the previous addresses for failed queries. It logs the
failure count and checks the template again on the next hourly run. A valid negative reply removes the
old addresses for that query. If all DNS queries fail, the saved list and its last refresh time stay unchanged.

Templates saved before this update have only a merged list of ranges. On a partial refresh the panel keeps
that original list alongside new addresses until it has received the missing answers. Removing entries from
a template clears this temporary fallback.

## Routing by name

A client with nothing but `AllowedIPs` cannot follow a name. A service behind a CDN answers with the cache nearest
to whoever asks, the caches stand in the networks of providers and change, and neither the addresses a pass found
nor the geo ranges of the service cover them. With the switch Route by name on (`standIns`), the names of the
template are not turned into addresses at all. The resolver of the panel answers a client of the template about one of them with a stand-in
address out of `198.19.0.0/16`: one address per name, the same for as long as the name is asked about, and the same
on every server as long as two names do not land on one address. The host leads the stand-in to the real address
the resolver got for the name and decides the connection by the real one, so the rules of the server see it as any
other ([dns.md](dns.md)).

Route by name is selected for new templates and the factory default template. It takes effect when the template
contains a domain or GeoSite entry. While active, the server resolves names at connection time using its routing rules.
The template's DNS choices are stored for use when calculating static addresses again.

The file of such a client carries the resolver of the panel as its only name server, and in `AllowedIPs` the
networks and addresses of the template, `198.19.0.0/16` and the address of the resolver. A geo key of addresses
(`geoip:`) stays a range: it serves the applications that go to addresses without asking a name, Telegram and
calls among them.

The switch works while the resolver of the panel answers the clients on port 53 and the firewall of the host lets
them reach it. The template is saved with the switch on in any case, and the form names what keeps it from working
with the command that mends it: the resolver off, the resolver on another port, or ufw keeping the clients of an
interface from it ([dns.md](dns.md)). An application with name servers of its own goes past the stand-ins; the guards of the resolver refuse the clients
the known ones ([dns.md](dns.md#what-the-host-gets)). A stand-in name answers no IPv6 address and no `HTTPS` record, so the client goes over
IPv4. A stand-in that leads nowhere, after a client came over from another server or for a name nobody asked about
for a week, is refused at once, and the client asks for the name again.

A template still assigned to clients cannot be deleted (`template-in-use`). The confirmation in the card footer
lists the clients. Unassign them in the template settings and save before retrying.

| Setting | Holds |
|---|---|
| Name | up to 64 characters, one of a kind |
| Entries | up to 256 geo keys, networks, addresses and domains; empty gives `0.0.0.0/0`, with `::/0` for a client with an IPv6 address |
| DNS | where the name servers come from (`dnsMode`): `auto` takes the choice of the server, `routing` the resolver of the panel while the routing needs it, `panel` the resolver, `network` no `DNS` line, `own` the addresses listed (`dns`), `endpoint` the name servers of the endpoint; a template saved with addresses and no choice picks `own`, see [dns.md](dns.md#the-name-servers-of-a-file) |
| MTU | 576 to 9000; empty gives 1420 |
| Keepalive | 0 to 65535 seconds, 0 turns it off; empty gives 25 |
| Route by name | on or off (`standIns`); works while the resolver of the panel answers its clients on port 53 |
| Server lists only | on or off (`presetsOnly`); needs a routing preset, see [Routing presets](#routing-presets) |

`GET /api/templates` lists the templates with their entries, the ranges they gave, the entries that gave
nothing, the time of the last pass, the number of clients that take each and their numbers (`clientIds`);
`GET /api/templates/{id}` returns one; `GET /api/templates/defaults` returns what an empty field gives, `::/0` among
the ranges when an interface carries IPv6, and the numbers of the clients without a template (`clientIds`); all three
need `state:read`. `POST /api/templates`, `PUT /api/templates/{id}`,
`POST /api/templates/{id}/refresh`, `POST /api/templates/preview` and `DELETE /api/templates/{id}` need
`clients:write`. A request writes
`entries`, never `allowedIps`. A client names its template in `templateId`; a number the panel does not hold is
refused with `unknown-template`.

`POST /api/templates` and `PUT /api/templates/{id}` take the clients of the template in `clients`, the numbers of
every client that takes it after the request: a client on the list leaves the template it took, a client of the
template missing from the list is left without a template, and a request without the field keeps the clients as they
are. A number the panel does not hold is refused with `unknown-client` (400), and nothing is written.
`PUT /api/templates/default/clients` with `clients`, the numbers of every client without a template after the
request, takes the templates off the clients on the list; a client without a template missing from the list is
refused with `default-keeps-clients` (400), because it leaves the default only for a template. It needs
`clients:write` and answers like `GET /api/templates/defaults`. The check of a template draft
(`POST /api/dns/check`) counts the clients the draft names in `clients`.

`POST /api/templates/preview` tells what a list of entries gives before a template is kept: how many ranges
came out, the first 1000 of them, the entries that gave nothing, and per entry how many ranges it gave and the
first 200. The panel asks it while a template is edited, so an entry shows what it brings and what stays when
it goes: a range two entries share is held by the one that remains. It needs `clients:write`. The panel
keeps the count beside the field: over 12000 ranges it warns that the speed may drop, over 16000 it does not
let the template be saved.

`GET /api/geo/entries?key=geosite:youtube&limit=200` shows what a geo key carries: how many entries and the first
of them, the ranges of a country or the names of a category, a name written `full:`, `keyword:` or `regexp:` when
it is matched that way. It needs `state:read`.

The same routes answer under `/api/templates/clients`, which is where the panel asks for them.

## Routing presets

A routing preset is a list a client of AmneziaGeo routes by, kept on the panel and handed out by the hello of
the endpoint. The panel holds them in the tab `Routing` of `Templates`, next to the client templates, and a client
template picks the presets its clients are handed.

A preset names what happens to the traffic of its entries, written the way a template writes them:

| Part | Does |
|---|---|
| Through the VPN | the entries go through the tunnel |
| Directly | the entries go past the tunnel |
| Block | the client drops the entries |
| All UDP through the tunnel | every UDP packet goes through the tunnel, whatever the entries say |
| Everything through the VPN | everything goes through the tunnel but what goes directly |

In `Through the VPN` and `Directly` a preset names applications too, which a template and `Block` do not:
`app:<name>`, a program the application of the client looks for on the device itself (`app:Telegram`,
`app:Telegram Desktop`), and the forms the client knows with a value, `app:path=`, `app:dir=`, `app:name=`,
`app:svc=` and `app:pkg=`. The panel keeps each as one line, spaces and all, and hands it out as it is written; a
client that finds no such program leaves the line out, and an application older than the names takes the line for
nothing.

Every preset carries an identifier of its own, given when it is added and never changed, and the time the list it
hands out was last changed: its name, its entries and the two switches. The hello hands both out with the list,
and the client knows the list by the identifier:

- a client that holds no list of the preset adds it, and puts it in use when the preset is on by default and the
  client routes by no list;
- a client that holds the list keeps what it holds. When the preset is newer, the card of the list offers the
  update, and the owner who takes it gets the name, the entries and the switches of the preset in place of what the
  list held; the list stays in use or out of use as it was;
- a preset kept `Read only` cannot be renamed, changed or removed in the application, only turned on and off for a
  configuration, and its newer version takes the place of the list at once, with the routes of a tunnel that uses
  it; the mark taken off makes it an ordinary list again;
- a list the owner removed comes back at the next hello;
- a list an application older than the identifiers added under the name of the preset is tied to the preset: left as
  it is when it holds the same, offered the update when it differs.

The card of the list shows where it came from: the name the configuration of the client goes by, the one the
subscription gives it. An application older than the identifiers reads the name, the entries and the switches
alone, and adds the list when it holds none under the name, as before.

The hello hands out the geo sources of the panel next to the presets. The client adds the sources it holds none of
at the address, and moves a source it holds under the same name and of the same kind to the address of the panel,
once per address, so the keys of a preset name lists the client has.

The settings of a preset name the templates that hand it out under `Templates`, each a link to the template: a
template added there takes the preset last among its presets, with its present presets named beside it among the
offers, and a template taken off drops the preset; both are kept by `Save` with the rest of the settings. The
number of templates in the list leads to the list of templates with that preset picked, and a template names its
presets as links. A preset still used by a template cannot be deleted (`preset-in-use`). The confirmation in the card footer
lists those templates. Detach them in the preset settings and save first. A template naming a preset the panel does not
hold is refused with `unknown-preset`.

| Setting | Holds |
|---|---|
| Name | up to 64 characters, one of a kind; the name of the list on the client |
| Through the VPN, Directly | geo keys, networks, addresses, domains and applications |
| Block | geo keys, networks, addresses and domains |
| Total entries | up to 1024 across Through the VPN, Directly and Block |
| All UDP through the tunnel | off by default |
| Everything through the VPN | off by default |
| On by default | off by default; the application puts the list in use when it adds it and routes by none |
| Read only | off by default; the application keeps the list as the panel hands it out and takes its versions as they come |

`GET /api/templates/routing` lists the presets with the number of templates that name each and their numbers
(`templateIds`), and
`GET /api/templates/routing/{id}` returns one; both need `state:read`. `POST /api/templates/routing`,
`PUT /api/templates/routing/{id}` and `DELETE /api/templates/routing/{id}` need `clients:write`. A request writes
`name`, `proxy`, `direct`, `block`, `allUdp`, `full`, `isDefault` and `readOnly`; the answer adds `uid`, the
identifier, and `updatedUtc`, the time the list was last changed: a change of `isDefault` or `readOnly` alone leaves
it as it stands, and a change that leaves either out keeps the mark. A client template names its presets in
`presets`, by number.
`POST` and `PUT` take the templates of the preset in `templates`, the numbers of every template that names it after
the request: a template on the list that does not name it takes it last, a template missing from the list drops it,
and a request without the field leaves the templates as they are. A number the panel does not hold is refused with
`unknown-template` (400), and nothing is written.

The utility of the server lists the presets with what each carries and its marks, `amneziageo-server preset list`,
and keeps one read-only or lets the applications change it, `amneziageo-server preset set <name> --readonly on|off`.

A template with `Server lists only` (`presetsOnly`) keeps the application of its clients to its presets: for the
configuration the application offers only the lists of its server, no list of the owner and no routing without a
list, and moves a configuration routed by a list of the owner onto the preset marked on by default, else the
first one; the mark taken off frees the choice and leaves the list in use as it is. It needs a preset: a template
with the mark and no preset is refused with `presets-only-without-presets` (400), a request that leaves the mark
out keeps it while the template names a preset, and a template that loses its last preset in the settings of a
preset loses the mark. The hello says it in `only` of `presets`. The utility lists the templates with their
clients, presets and the mark, `amneziageo-server template list`, and sets the mark,
`amneziageo-server template set <name> --presets-only on|off`.

