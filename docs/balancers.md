# The balancers

A balancer selects from registered linked servers under one name. An ordered routing rule chooses it as its
processing method, then the connection uses a member according to its strategy. Linked-server and balancer names
share a namespace. The settings open on a separate page under **Routing → Balancers**.

## Rights

| Route | Right |
|---|---|
| `GET /api/balancers` | `state:read` |
| `GET /api/balancers/{id}` | `state:read` |
| `GET /api/balancers/draft` | `routing:write` |
| `POST /api/balancers` | `routing:write` |
| `PUT /api/balancers/{id}` | `routing:write` |
| `POST /api/balancers/{id}/switch` | `routing:write` |
| `POST /api/balancers/{id}/move` | `routing:write` |
| `POST /api/balancers/{id}/remove` | `routing:write` |
| `DELETE /api/balancers/{id}` | `routing:write` |

## The settings of a balancer

| Setting | Holds |
|---|---|
| Name | what the rules call the balancer by, up to 32 characters |
| Strategy | `priority`, `random` or `best` |
| Linked servers | up to 16 registered connections, in the order they are taken |
| DNS | optional default resolvers; empty uses the DNS of the selected linked server |
| On | whether the rules that name the balancer go on the host |

## Member connections

**Add a member** and the selector in an existing row offer the same paths for a connection.
**Primary** reaches the linked VPN server without a proxy. **Proxy** shows the host, port and
transport, omitting the proxy path. A local **Direct** member uses the current host’s internet connection.

The `proxyChoices` object maps member names to choices. Keep only keys for members in this balancer.

| Value | Meaning |
|---|---|
| No entry for the member | Follow the shared path. Existing settings keep this behavior until you select a path. |
| Empty string | Use the primary connection without a proxy. |
| `configured` | Use the WebSocket proxy configured on a `ws` connection. |
| Offer ID | Use a compatible proxy advertised by this linked server. |

Omitting the entire object on update retains the stored choices for members that remain in the group.
A member can use only one path at a time. If two enabled rules or balancers request different explicit
paths for the same connection, the server reports `outbound-proxy-conflict`. Match their choices, set a rule
to **Follow shared path**, or use separate client configurations for independent paths.

## Route DNS

Rules set to **Route DNS** use the balancer’s resolvers when present, otherwise the selected member’s DNS.
**System DNS of this server** uses the current host’s resolvers. Custom DNS settings keep their own resolvers
and any existing per-member overrides. The preview can show several DNS addresses for **Random**.

## Move rules or remove a balancer

Renaming a balancer updates the rules that reference it. In **Use → Rules**, select **×** beside a rule,
choose its new route and save. This changes the route and clears the rule’s previous explicit proxy choice.
The rule keeps its position, filters, enabled state and DNS settings. **Route DNS** follows the new route.

Use `PUT /api/balancers/{id}` with the balancer settings and `ruleLinks` to change individual assignments.
Do not combine `ruleLinks` with the legacy `rules` field. Each change includes the rule ID, its current route
(`fromAction`, `fromOutbound`) and its new route (`action`, `outbound`). Use `out` with a linked server or balancer
name, or `direct` or `block` with an empty outbound. If the current route has changed, reload the rules before retrying.

Use `DELETE /api/balancers/{id}` for an unreferenced balancer. Otherwise, the panel’s **Delete** action asks
for a replacement for every rule, including disabled rules and the default rule if it uses this balancer.
**Confirm** submits `POST /api/balancers/{id}/remove`. For example, if rule 7 is the only rule using
`office`, the following body moves it to the linked server `south` and removes `office` in one transaction.

```json
{
  "ruleLinks": [
    { "id": 7, "fromAction": "out", "fromOutbound": "office", "action": "out", "outbound": "south" }
  ]
}
```

An incomplete set of replacements returns `balancer-in-use`. The server validates all changes before moving
the rules. A successful removal returns HTTP 204.

## The strategies

`priority` picks the first available member in configured order. `random` picks an available member
for each new connection. `best` chooses the lowest measured latency when all available members share
the same probe destination and have samples, otherwise it follows priority order. Existing Round and
By client values are presented as Priority in the current editor.

## What carries traffic

An outbound counts while its probe gets through: a question to a name server sent under the mark of the
outbound, with the address and the period held by the outbound itself, see [outbounds.md](outbounds.md).
Two probes that miss in a row take a member off, and one answer brings it back. Until an outbound is
probed the handshake stands in: an outbound through the host itself always counts, and a tunnel counts
while its last handshake is under three minutes old. The server reads this back every fifteen seconds, and
when the set of live outbounds is other than before it lays the whole ruleset again, so a member that went
quiet is replaced without anyone touching the panel. A change made in the panel does not wait for that round:
laying the rules reads the members off the host first, so an outbound turned off, removed or taken out of a
group leaves the ruleset at once. An outbound that was turned on joins it as soon as it carries traffic, which
takes a handshake or a probe.

## What the host takes

A rule with a single selected member sets the member's mark. Random selects a live member with
an nftables random map. Connection tracking retains the chosen mark for subsequent packets.
A linked server can be listed with distinct connection choices. Each peer runs one path at a time.
Independent concurrent paths require different client configurations.

## When a rule stays off the host

| Code | Means |
|---|---|
| `balancer-off` | the balancer is turned off |
| `no-live-member` | nothing the balancer picks from is enabled and answering |

An outbound the panel no longer holds is passed over, and one that is turned off is not picked. Both codes
say the way out is gone rather than the rule is wrong, so the rule drops what it matches until a member
carries again; see the reasons in `rules.md`.

## What the panel shows

Members, strategy and DNS are edited on a separate page. The DNS preview follows the current draft and available
member metadata. Save retains the editor. Close or follow the breadcrumbs to return to the originating list and its filter. A balancer opened from an unfinished rule returns to that retained draft.
