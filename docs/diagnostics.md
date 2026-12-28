# Diagnostics

See [Checking the next boot](install.md#checking-the-next-boot) for kernel and AmneziaWG diagnostics, host commands and recovery.

Open **Settings → Diagnostics** to check service status, read the event or connection log, or check server startup.

## Services

Access to the **Services** tab requires `state:read`. It shows installed components, their status and the latest service checks. **Check services** requests a new report. See [the services](overview.md#the-services) for the corresponding API.

The Overview and header link to `/settings/diagnostics?tab=services`. The legacy path `/settings/services` redirects to that tab. Issue links open settings or a specific event when the role can access the destination.

## Server startup and event log

These tabs require `access:write`. **Connections** is also available with that permission when AmneziaGeo runs as part of the panel.

| Route | Right | Returns |
|---|---|---|
| `GET /api/host/boot` | `access:write` | current and next kernels, repair target, reasons, ordered steps and progress. Use `?refresh=true` to recheck |
| `POST /api/host/boot/repair` | active built-in administrator session with `access:write` and `updates:write` | accepts the exact `target` and `plan` after a fresh check. Returns 202 on start or 409 when busy or changed. API tokens cannot start repair |
| `GET /api/diagnostics` | `access:write` | the runtime, the system, the kernel release and what `wstunnel --version` prints |
| `GET /api/diagnostics/log` | `access:write` | up to 500 latest events, newest first. `level` matches one level, `orHigher=true` includes higher levels, `reference` opens one event |
| `GET /api/diagnostics/log/level` | `access:write` | the minimum level for new journal events |
| `PUT /api/diagnostics/log/level` | `access:write` | saves and applies a threshold such as `{"minimumLevel":"Warning"}` |

Open **Settings > Server and services > About** to see component and system versions.
The panel also links to this information from **About** in the sidebar. VPN address conflicts remain
in **Diagnostics > Events**. The versions of the panel and of the AmneziaWG module come from `/api/health` and `/api/overview`.

## The event log

Open **Settings → Diagnostics → Events**. **Minimum log level** controls which new events the panel
keeps in memory and writes to `journal.db`. The levels in ascending order are `Trace`, `Debug`, `Information`,
`Warning`, `Error` and `Critical`. For example, `Warning` also records errors and critical events.
The selection takes effect immediately and survives a restart. Until the first change the panel uses
`Logging:LogLevel:Default` (normally `Information`). ASP.NET Core and Entity Framework keep their own
category filters. Console logging uses the host configuration.

**Minimum display level** defaults to **All levels**, including events saved before the recording threshold
changed. Choose **Warning** to see warnings, errors and critical events. The filter searches saved and
buffered events and returns up to 500 matches, newest first.
Filtering leaves the recording threshold and history unchanged. A direct link to an event bypasses the filter.

Successful log cleanups, routine template refreshes and checks of unchanged geo sources use `Trace`.
A cleanup failure still produces a warning. The connection log has its own switch and retention period.

The panel keeps its threshold and events in `journal.db` beside the panel database. The writer collects
queued events for one second and saves them in a transaction. At startup the panel reads the latest
500 records back from the file.

The file keeps at most a hundred thousand records and 32 MB together with its write-ahead log. Past either
limit the oldest records go: a tenth of the limit of records at once, or a tenth of the records at a time
until the file fits. `Journal__MostRecords` and `Journal__MostBytes` in the environment of the panel set other
limits, no lower than 1000 records and 1 MB. A record keeps at most 4000 characters of its message, 200 of
its category and 1000 of its fault. At most 10000 records wait for the file; the ones past that stay on the
page alone. The file is not copied by the backups. A panel that cannot open the file keeps its journal in
memory and says so in it.

What the process prints goes where the host keeps it: to journald under systemd (by default at most 10% of
its file system and not over 4 GB), to the log of the container under Docker (`json-file`, 10 MB in 3 files,
as the compose file of the menu and `deploy/docker/compose.yaml` set it).

## The connection log

The connection log keeps one record for every new connection of a client: when it was decided, the client
and the address it came from, the interface it came in on, the protocol, the address and the port it went to,
the name the resolver of the panel answered that address for, how it was carried, whether it left the host
itself or was handed to another server, and what came back to it. It is off until it is turned on.

| Route | Right | Does |
|---|---|---|
| `GET /api/access` | `access:write` | the settings, whether the log runs, why not, the records lost, how many records the log holds, over what time and in how many bytes |
| `PUT /api/access` | `access:write` | takes `{"isEnabled": true, "days": 7}`; a field left out stays as it is |
| `GET /api/access/records` | `access:write` | one page of records, the newest first |
| `GET /api/access/summary` | `access:write` | what the records came to, put together one way |
| `DELETE /api/access/records` | `access:write` | removes every record |

`records` and `summary` take `from` and `to` (ISO 8601; the last hour when left out), `client` (a client or a
source address), `verdict`, `way` (an outbound), `path`, `outcome` (one outcome, or `failed` for `empty`,
`reset`, `silent` and `unreachable`) and `search` (a part of the name, the address, the rule or the client). `records` also takes `limit`
(200 by default, 1000 at most) and `before`, the number of the record the page ends before. `summary` takes
`by`: `domain` (the default, the last two labels of the name, three under a country with second level domains),
`name`, `rule`, `way` or `client`; it returns the total, the counts by verdict, by outbound, by path and by
outcome, and up to 500 groups, the largest first, each with how many of its records got through (`ok`) and
how many did not (`failed`).

| Verdict | Means |
|---|---|
| `out` | sent out through the outbound in `way`; `via` names the balancer that picked it |
| `host` | let out the way the host sends its own: by a direct rule, the direct list, or no rule at all |
| `block` | dropped by a blocking rule or the block list |
| `held` | dropped while the channel of its rule, named in `way`, carries nothing |
| `guard` | dropped by a guard of the resolver, `dot` or `doh` in `way` |

| Path | Means |
|---|---|
| `local` | left through the uplink of the host: no rule, a direct rule, or an outbound of kind `local` |
| `relay` | handed to another server through the tunnel of an outbound of kind `wg` or `ws` |

| Outcome | Means |
|---|---|
| `ok` | the other side answered: with data over TCP, with any packet over the other protocols |
| `empty` | the other side took the TCP connection and sent nothing in 10 seconds |
| `closed` | the peer closed TCP normally (FIN) before the log observed any reply data |
| `reset` | the TCP connection was reset before the log observed any reply data |
| `silent` | nothing came back in time: 10 seconds after the last packet that asked, 30 at most |
| `unreachable` | an ICMP error came back: the address or the port cannot be reached |

A `closed` connection counts toward the total only. It contributes to neither successes nor failures.
Once a response has been recorded as `ok`, a later FIN or RST leaves that result unchanged.
Older `reset` records can include normal closes because the log did not store the original TCP flags.

A connection the panel dropped (`block`, `held`, `guard`) has no path and no outcome, and neither has one the
panel stopped watching because the log was turned off or the panel stopped.

### How the records are taken

The kernel decides a connection once, on its first packet, in the chain `decide` of the table
`inet amneziageo_rt` (see [rules.md](rules.md)). While the log runs, every line of that chain hands the packet it
decides to log group 7317 before its verdict, under a prefix that names the rule and the verdict (`ag:o:12`,
`ag:b:-1`, `ag:g:dot`), and a last line hands over what no rule took (`ag:n`). The panel takes the group over
netlink (NFLOG) with the first 96 bytes of each packet. The kernel loads `nfnetlink_log` and `nft_log` itself
when the group is taken and when the ruleset first names it. A host that cannot take the ruleset with the log
gets it without, and the log says why.

A connection the panel carried itself to read its name, see
[dns.md](dns.md#names-read-out-of-the-connections), never reaches those lines: the panel writes its record, with
the name the connection told and the outcome the panel saw.

The log also watches what comes back. While it runs, `prerouting` puts bit `0x00010000` on the connection mark
of every connection it lets out, and the chain `answer` on the postrouting hook, which the answers the host
passes on and the ones it gives itself both go through, hands to the same group, under `ag:r`, the first packet
that comes back to such a connection and, over TCP, the first packet with PSH, RST or FIN. Bits `0x00020000` and `0x00040000` note what went, so no other packet of the connection is
handed over. An error about MTU (`fragmentation needed`, `packet too big`) is not an answer. The mark that sends
a connection to its outbound lives in the low 16 bits of the connection mark and is taken back masked
(`ct mark and 0x0000ffff`), so the bits of the log never reach the routing rules. The panel holds a record
until its outcome is known and writes it then, in the place its time puts it.

A connection nothing came back to yet asks again: a repeated SYN, a UDP packet sent once more, a packet the panel
dropped sent again. The kernel decides each of them anew, and the panel folds them into the one record of the
connection instead of making a new one: it waits 10 seconds after the last of them, or after the other side took
the connection, 30 seconds at most from the first packet, and a connection that goes on asking the same way
keeps its one record for 3 minutes.

Nothing waits on the log. NFLOG does not hold a packet: the kernel copies its head to the socket and lets it go
on, and when the socket is full it drops the copy. The panel reads the socket on a thread of its own and hands
the records to the writer through a bounded queue that never blocks: what does not fit is dropped and counted
in `lost`. The writer puts the names on the records and writes what came within a second in one step. At most 65536
connections wait for their outcome; past that a record is written at once without one. The resolver keeps
the names it answered with in memory while the log runs, and forgets them when it stops.

The records live in `access.db` beside the database of the panel, not in the database itself, and are not
copied by the backups. A record is kept for `days` days (7 by default, 1 to 90), and the log keeps at most one
million records, the oldest going first. The questions to the resolver of the panel (port 53 while the resolver
runs) are left out: they are answered by the panel, and the names they bring are on the records of the
connections that follow.
