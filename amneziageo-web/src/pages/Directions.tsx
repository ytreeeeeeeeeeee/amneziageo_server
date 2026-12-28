import { RequestProblem } from "@/components/RequestProblem"
import { kindKey } from "@/components/routeKind"
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom"
import { useFailure } from "@/api/failure"
import { useMoveOutbound, useOutbounds } from "@/api/outbounds"
import type { Outbound } from "@/api/outbounds"
import { useRoutingEntries } from "@/api/routingEntries"
import { scopes } from "@/api/scopes"
import { FederationPeers } from "@/components/FederationPeers"
import { Find } from "@/components/fields"
import { Move } from "@/components/Move"
import { RoutingSettings, RoutingToolbar } from "@/components/RoutingEditor"
import { LinkedServerActions } from "@/components/ServerEntry"
import { useMayPair } from "@/components/useServerEntry"
import { Rows } from "@/components/Rows"
import { alarmLine, card, secondary } from "@/components/styles"
import { bytes } from "@/format"
import { useLanguage, useText } from "@/i18n"
import { ChannelState } from "@/components/RouteStates"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function Directions() {
  const t = useText()
  const language = useLanguage()
  const user = useAppSelector((state) => state.auth.user)
  const navigate = useNavigate()
  const { state } = useLocation()
  const outboundPending = (state as { outboundPending?: boolean } | null)?.outboundPending === true
  const [params, setParams] = useSearchParams()
  const outbounds = useOutbounds()
  const failed = useFailure(outbounds)
  const rules = useRoutingEntries().data ?? []
  const move = useMoveOutbound()
  const registered = outbounds.data ?? []
  const all = registered.filter((one) => one.parentId == null && one.kind !== "local")
  const may = holds(user, scopes.manageRouting)
  const mayPair = useMayPair()
  const find = params.get("find") ?? ""
  const shown = all.filter((one) => (one.name + " " + addressOf(one)).toLowerCase().includes(find.trim().toLowerCase()))

  function filter(value: string) {
    const next = new URLSearchParams(params)
    next.delete("edit")
    if (value === "") {
      next.delete("find")
    } else {
      next.set("find", value)
    }
    setParams(next, { replace: true })
  }

  return (
    <>
      <RoutingToolbar actions={<>
        {may && outbounds.isSuccess && <Link className={secondary} to="/routing/channels/new?kind=interface">{t("outbounds.kindInterface")}</Link>}
        <LinkedServerActions role="amnezia" mayPair={mayPair} mayImport={mayPair || (may && outbounds.isSuccess)} />
      </>}>
        <Find value={find} onChange={filter} className="min-w-0 flex-[1_1_12rem] sm:max-w-72" />
      </RoutingToolbar>
      <FederationPeers find={find} manage={mayPair} />
      {outboundPending && <div role="status" className={alarmLine}>{t("outbounds.savedPending")}</div>}
      <h2 className="mt-4 mb-2 font-semibold">{t("routing.outbounds")}</h2>
      <div className={card}>
        {failed !== null && <div className={alarmLine}><RequestProblem error={failed} /></div>}
        {outbounds.isPending && <div className="p-4 text-muted">{t("outbounds.loading")}</div>}
        <Rows name="routing-linked-servers" items={shown} keyOf={(one) => one.id}
          drag={may && find === "" ? {
            title: t("rules.drag"),
            disabled: move.isPending,
            onMove: (one, to, up) => void move.mutateAsync({ id: one.id, up, targetId: to.id }).catch(() => undefined),
          } : undefined}
          columns={[
            {
              key: "name", caption: t("outbounds.name"), width: 200, lead: true,
              cell: (one) => <div>
                {may
                  ? <Link to={`/routing/channels/${one.id}/edit`} className="font-semibold text-ink [overflow-wrap:anywhere] hover:text-brand-ink">{one.name}</Link>
                  : <span className="font-semibold text-ink">{one.name}</span>}
                <div className="mt-1 text-xs"><ChannelState outbound={one} t={t} language={language} /></div>
              </div>,
            },
            { key: "kind", caption: t("outbounds.kind"), width: 150,
              cell: (one) => t(kindKey(one.kind)) },
            {
              key: "address", caption: t("outbounds.host"), wrap: true,
              cell: (one) => <div className="[overflow-wrap:anywhere]">
                {addressOf(one)}
                <div className="mt-1 text-xs text-muted">DNS: {one.dns?.join(", ") || "-"}</div>
                {one.state?.rxBytes != null && one.state.txBytes != null && <div className="mt-1 text-xs text-muted">
                  {bytes(t, one.state.rxBytes) + " / " + bytes(t, one.state.txBytes)}
                </div>}
              </div>,
            },
            { key: "rules", width: 80, caption: t("tab.rules"), cell: (one) => rules.filter((rule) => rule.action === "out" && registered.some((link) => link.name === rule.outbound
                && (link.id === one.id || link.parentId === one.id))).length },
            {
              key: "actions", width: 120, caption: t("outbounds.actions"), tail: true,
              cell: (one) => may && <div className="flex justify-end gap-1">
                <Move first={all[0]?.id === one.id || move.isPending}
                  last={all.at(-1)?.id === one.id || move.isPending}
                  upTitle={t("outbounds.up")} downTitle={t("outbounds.down")}
                  onMove={(up) => {
                    const target = all[all.findIndex((server) => server.id === one.id) + (up ? -1 : 1)]
                    if (target !== undefined) {
                      void move.mutateAsync({ id: one.id, up, targetId: target.id }).catch(() => undefined)
                    }
                  }} />
                <RoutingSettings onClick={() => navigate(`/routing/channels/${one.id}/edit`)} />
              </div>,
            },
          ]}
        />
      </div>
      {move.error && <div className="mt-2 text-sm text-alarm"><RequestProblem error={move.error} /></div>}
    </>
  )
}

function addressOf(outbound: Outbound): string {
  switch (outbound.kind) {
    case "local": return ""
    case "interface": return outbound.interfaceName
    default: return outbound.host + (outbound.port ? ":" + outbound.port : "")
  }
}
