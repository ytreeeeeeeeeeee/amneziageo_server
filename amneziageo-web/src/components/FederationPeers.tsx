import { RequestProblem } from "@/components/RequestProblem"
import { Link, useSearchParams } from "react-router-dom"
import { useServerList } from "@/api/federation"
import type { FederationDirection, FederationRole, RoleDirection, ServerSummary } from "@/api/federation"
import { Find, Pick } from "@/components/fields"
import {
  federationDirections, federationLinkState, federationPeerPath, federationRoles, federationStatuses, filterPeers,
} from "@/components/federationWords"
import { Rows } from "@/components/Rows"
import type { Column } from "@/components/Rows"
import { LinkStatus } from "@/components/ServerEntry"
import { card, chip } from "@/components/styles"
import { useText } from "@/i18n"
import { useAbove, wideQuery } from "@/theme/width"

const arrows = { send: "↑", receive: "↓", both: "↑↓" }
const filters = ["peerFind", "peerService", "peerDirection", "peerStatus"] as const

export function FederationPeers({ find, manage }: { find: string, manage: boolean }) {
  const t = useText()
  const peers = useServerList(manage)
  const shown = peers.data?.filter((peer) => peer.address.toLowerCase().includes(find.trim().toLowerCase())) ?? []

  return <>
    {peers.error && <div role="alert" className="mb-4 text-sm text-alarm"><RequestProblem error={peers.error} /></div>}
    {shown.length > 0 && <section aria-label={t("federation.title")} className={`mb-4 ${card}`}>
      <h2 className="border-b border-line px-4 py-3 text-sm font-semibold text-ink">{t("federation.title")}</h2>
      <PeerTable peers={shown} manage={manage} routing />
    </section>}
  </>
}

export function PeerRows({ manage, role, query }: {
  manage: boolean
  role?: FederationRole
  query: ReturnType<typeof useServerList>
}) {
  const t = useText()
  const { data: all, error } = query
  const peers = role ? all?.filter((peer) => peer.roles.some((item) => item.role === role)) : all
  if (error) { return <p role="alert" className="p-4 text-sm text-alarm"><RequestProblem error={error} /></p> }
  if (!peers?.length) { return <p className="p-4 text-sm text-muted">{t(peers ? "outbounds.empty" : "apiTokens.loading")}</p> }
  return <PeerTable peers={peers} manage={manage} role={role} />
}

function PeerTable({ peers, manage, role, routing = false }: {
  peers: ServerSummary[]
  manage: boolean
  role?: FederationRole
  routing?: boolean
}) {
  const t = useText()
  const wide = useAbove(wideQuery)
  const [params, setParams] = useSearchParams()
  const find = routing ? "" : params.get("peerFind") ?? ""
  const service = role ?? params.get("peerService") ?? ""
  const direction = params.get("peerDirection") ?? ""
  const status = params.get("peerStatus") ?? ""
  const states = new Set(peers.map((peer) => federationLinkState(peer).text))
  const shown = filterPeers(peers, { find, service, direction, status })
  const filtered = find || (!role && service) || direction || status

  function filter(key?: typeof filters[number], value = "") {
    const next = new URLSearchParams(params)
    if (!key) {
      for (const name of filters) { next.delete(name) }
    } else if (value) {
      next.set(key, value)
    } else {
      next.delete(key)
    }
    setParams(next, { replace: true })
  }

  const tools = <div className="flex flex-wrap items-end gap-3 [&>div]:min-w-0 [&>div]:flex-[1_1_10rem]">
    {!role && <Pick id="peer-service" caption={t("federation.service")} value={service} onChange={(v) => filter("peerService", v)}>
      <option value="">{t("routing.all")}</option>
      {Object.entries(federationRoles).map(([key, label]) => <option key={key} value={key}>{t(label)}</option>)}
    </Pick>}
    <Pick id="peer-direction" caption={t("federation.direction")} value={direction} onChange={(v) => filter("peerDirection", v)}>
      <option value="">{t("routing.all")}</option>
      {Object.entries(federationDirections).map(([key, label]) =>
        <option key={key} value={key}>{arrows[key as FederationDirection]} {t(label)}</option>)}
    </Pick>
    <Pick id="peer-status" caption={t("components.state")} value={status} onChange={(v) => filter("peerStatus", v)}>
      <option value="">{t("routing.all")}</option>
      {[...federationStatuses].filter((key) => states.has(key) || key === status).map((key) =>
        <option key={key} value={key}>{t(key)}</option>)}
    </Pick>
    {!routing && <Find value={find} onChange={(v) => filter("peerFind", v)} className="min-w-0 flex-[2_1_12rem]" />}
    {filtered && <button type="button" className="h-10 text-sm text-brand-ink hover:underline"
      onClick={() => filter()}>{t("federation.resetFilters")}</button>}
  </div>

  const columns: Column<ServerSummary>[] = [
    {
      key: "address", caption: t("outbounds.host"), lead: true, wrap: true, sort: (peer) => peer.address,
      cell: (peer) => {
        const path = routing ? federationPeerPath(peer.serverId)
          : `/settings/servers/peers/${encodeURIComponent(peer.serverId)}${role ? `?role=${role}` : ""}`
        const name = "font-medium text-ink [overflow-wrap:anywhere]"
        return <>
          {manage ? <Link className={`${name} hover:text-brand-ink`} to={path}>{peer.address}</Link>
            : <span className={name}>{peer.address}</span>}
          {!wide && <div className="mt-1 text-xs font-normal">
            <LinkStatus peer={peer} />
            <div className="mt-2 flex flex-wrap gap-2">
              {peer.roles.map((item) => <span className={`inline-flex items-center gap-1.5 ${chip}`} key={item.role}>
                {t(federationRoles[item.role])}
                <Direction item={item} />
              </span>)}
            </div>
          </div>}
        </>
      },
    },
    {
      key: "status", caption: t("components.state"), width: 172, wrap: true,
      sort: (peer) => t(federationLinkState(peer).text),
      cell: (peer) => wide && <LinkStatus peer={peer} />,
    },
  ]
  if (!role) {
    columns.push({
      key: "service", caption: t("federation.service"), width: 188,
      sort: (peer) => peer.roles.map((item) => t(federationRoles[item.role])).join(", "),
      cell: (peer) => wide && <div className="flex flex-col items-start gap-1">
        {peer.roles.map((item) => <span key={item.role} className={`h-7 max-w-full truncate ${chip}`}>
          {t(federationRoles[item.role])}
        </span>)}
      </div>,
    })
  }
  columns.push({
    key: "direction", caption: t("federation.direction"), width: 144,
    sort: (peer) => peer.roles.map((item) => t(federationDirections[item.direction])).join(", "),
    cell: (peer) => wide && <div className="flex flex-col items-center gap-1">
      {peer.roles.map((item) => <Direction key={item.role} item={item} />)}
    </div>,
  })

  return <Rows name="peers" items={shown} columns={columns} keyOf={(peer) => peer.serverId} tools={tools} sortDefault />
}

function Direction({ item }: { item: RoleDirection }) {
  const t = useText()
  const label = t(federationDirections[item.direction])
  return <span role="img" aria-label={`${t(federationRoles[item.role])}, ${label}`} title={label}
    className="inline-flex h-7 shrink-0 items-center text-lg font-semibold text-brand-ink">
    {arrows[item.direction]}
  </span>
}
