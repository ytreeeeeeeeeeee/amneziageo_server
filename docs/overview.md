# The overview of the host

`Overview` is the first page of the panel and it reads `GET /api/overview` every two seconds under the
right `state:read`. The answer carries the numbers of the host and the window the graphs are drawn from.

## Where the numbers come from

| Card | Source |
|---|---|
| CPU | the head of `/proc/stat`, the busy share between two readings; the model, the cores and the clock from `/proc/cpuinfo` |
| RAM | `MemTotal` and `MemAvailable` of `/proc/meminfo` |
| Swap | `SwapTotal` and `SwapFree` of `/proc/meminfo` |
| Storage | the drive the root sits on |
| Overall speed | the bytes of every interface but the loopback in `/proc/net/dev`, the growth between two readings |
| Connections | `inuse` of `TCP`, `UDP` in `/proc/net/sockstat` and of `TCP6`, `UDP6` in `/proc/net/sockstat6` |
| Uptime | `/proc/uptime` for the host, the start of the process for the panel |
| Process | the working set and the threads of the panel |
| Addresses | IPv4 and IPv6 addresses for the panel, hidden until the user selects the eye icon. Public DNS records or local addresses can appear depending on the panel address. |

The head of the page reads `/sys/module/amneziawg`: the version the module reports and the interfaces
whose `uevent` carries `DEVTYPE=amneziawg`. Beside the version of the panel it shows the release newer than the
panel, see [updates.md](updates.md).

Overview shows current service failures and links to their settings. The full status and listener list is
under [Settings → Diagnostics → Services](diagnostics.md#services). The header indicator links to that list.

The card `Backup` beside the uptime downloads a copy of the database for a role with `backup:read` and restores
the panel from such a file for a role with `access:write`, after a question; see [install.md](install.md).

## Stop and start AmneziaWG

`GET /api/panel/awg` requires `state:read`. Use `PUT /api/panel/awg` with `interfaces:write`
and `{"running":false}` to stop the managed interfaces. The panel keeps running and saves this
choice across restarts. Clients using these interfaces lose their connection, including access
to the panel through the tunnel. Keep another path to the panel available.

Send `{"running":true}` to start enabled interfaces with enabled clients. Check `settled` to see
whether the running state matches the requested state. Neither operation changes the saved
interface or client keys.

## The services

The panel checks services at startup, after relevant settings are applied and when the resolver, subscription
service or update service signals a change. It schedules a check when a certificate warning is due or a WebSocket
front has restarted. To check changes made outside the panel, such as a host firewall edit, select
**Check services** on **Overview** or **Settings → Diagnostics → Services**. The last fault stays visible with a spinner
while the check runs. Saving again during a check queues another pass with the latest settings.

`GET /api/overview/services` returns the last report and the service kinds under review in `checking`.
`GET /api/overview/services/events` streams revision changes so the panel can refresh that report.
`POST /api/overview/services` requests a fresh check, including the configured DNS paths and the remote update service.
All three endpoints require `state:read`.

| Service | Listed when | Down when |
|---|---|---|
| `subscription` | the subscriptions are turned on | on a port of their own: the host refused the port (`port-refused`) or the firewall keeps it closed (`port-closed`); on the ports of the endpoints: none of those ports answers (`no-endpoint`) |
| `endpoint` | the endpoint is turned on | it names no host, so the files of its clients carry no `Endpoint` (`no-host`), its interface is not on the host (`interface-down`, with `no-module` when the module is not loaded), the host refused its TCP port (`port-refused`), its websocket front does not run (`front-down`), fell over since the check before (`front-fell`) or does not listen on its loopback port (`front-deaf`), the firewall keeps its UDP or TCP port closed (`port-closed`) |
| `dns` | the resolver of the clients runs: it is automatic and the routing needs it | the local resolver is down (`resolver-down`). DNS route failures are listed separately in `dnsFailures` |
| `certificate` | the panel or the subscriptions on a port of their own answer under a certificate file | the file does not read (`certificate-unreadable`) or the certificate ran out (`certificate-expired`) |

Each service carries its ports, whether it answers on the port of the panel, what the TCP port of an endpoint
hands out (`hello`, `speed`, `websocket`, `subscription`), the faults with what the host said, and since when it
works or does not. The port of the panel is never counted as refused. The front is read off `systemctl show`
(`ActiveState`, `NRestarts`, `ExecMainStatus`) on a host with systemd and off the process the panel runs
otherwise; whether it listens is read off `/proc/net/tcp` and `/proc/net/tcp6`, so the check never connects to it.
Checks triggered by a save or a manual request read the [host firewall](firewall.md) again. The panel cannot see a firewall outside the host, the one of the hoster among them.

A certificate is listed once for each chain file: the one of the panel, under which the TCP ports of the
endpoints and the subscriptions on the port of the panel answer as well, and the one the subscriptions answer
under on a port of their own. It carries the name it was issued for and `until`, when it runs out. A
certificate that runs out in less than 14 days works and carries the note `certificate-expiring` with the
whole days left under `notes`. A port that answers under a certificate made up has none listed.

A service that stops working writes `the service <name> is down: <faults>` to the log of the panel, one that
works again writes `the service <name> works again`, and a certificate that comes within 14 days of its end
writes `the certificate <name> runs out in <days> days` once. The line for the menu of the host, like
`2 of 3 down: subscriptions (port-refused), endpoint awg1 (port-closed udp 443)` or `all 3 work`, where a closed port
carries its protocol and number, goes to the file
`services` beside the database whenever it changes; while the panel runs, the status of the menu shows it as
`Services:` and item 18 as `services:`.

## The window

`SystemMonitor` beats every two seconds and keeps the last 120 readings, four minutes of history. A beat
turns two readings into one point: the load of the processor, the memory, the swap and the storage taken,
the bytes a second up and down, the sockets open. `AVG` and `PEAK` under a card are counted over that
window, and so is `peak` beside the speed.

The counters of the kernel restart with the host, so a reading below the one before it gives no rate at
all instead of a negative one.

## The parts

| Where | Holds |
|---|---|
| `AmneziaGeo.Server.Core/Status/ProcText.cs` | the parsers of the /proc text, plain functions over a string |
| `AmneziaGeo.Server.Core/Status/SystemProbe.cs` | the files, the drive, the interfaces and the process |
| `AmneziaGeo.Server.Core/Status/SystemMonitor.cs` | the beat, the window and the answer |
| `AmneziaGeo.Server.Api/Status/OverviewEndpoints.cs` | the routes under `state:read` |
| `AmneziaGeo.Server.Api/Status/ServiceHealth.cs` | the checks of the services, plain functions over what was read |
| `AmneziaGeo.Server.Api/Status/ServiceWatch.cs` | the watch: what it reads off the host, the log and the line for the menu |
| `AmneziaGeo.Server.Api/Status/ServiceCertificates.cs` | what the file of a certificate says |
| `amneziageo-web/src/components/ServicesAlert.tsx` | the services that are down, in the header of every page |
| `amneziageo-web/src/pages/Dashboard.tsx` | the page |
| `amneziageo-web/src/components/Chart.tsx` | the graphs, plain SVG |

Reading the host asks for no privilege of the kernel: the panel runs the overview as it runs, and only the
interfaces of the tunnels need `CAP_NET_ADMIN`.
