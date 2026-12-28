import { InlineValidation } from "@/components/FormValidation"
import { RequestProblem } from "@/components/RequestProblem"
import { useState } from "react"
import { Link, useNavigate, useSearchParams } from "react-router-dom"
import { reason } from "@/api/auth"
import { useBalancers } from "@/api/balancers"
import { useClients } from "@/api/clients"
import { useConfigs } from "@/api/configs"
import { findingsOf, useDnsConflicts } from "@/api/dns"
import { useFailure } from "@/api/failure"
import { useOutbounds } from "@/api/outbounds"
import { useEntryDefaults, useMoveEntry, usePlaceEntry, useRoutingEntries, useSwitchEntry } from "@/api/routingEntries"
import type { RoutingEntry } from "@/api/routingEntries"
import { scopes } from "@/api/scopes"
import { useTrafficRules } from "@/api/trafficRules"
import { Dialog } from "@/components/Dialog"
import { DnsChoiceLabel, EffectiveDns } from "@/components/EffectiveDns"
import { DnsMark } from "@/components/DnsMark"
import { Find, Knob, Pick } from "@/components/fields"
import { clientTo, configTo, wayTo } from "@/components/members"
import { Move } from "@/components/Move"
import { connectionCaption, connectionRoot } from "@/components/outboundConnections"
import { RoutingExchange } from "@/components/RoutingExchange"
import { RoutingSettings, RoutingToolbar } from "@/components/RoutingEditor"
import { RowActions } from "@/components/RowActions"
import { Rows } from "@/components/Rows"
import { alarmLine, card, danger, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import { RouteTest } from "@/pages/RouteTest"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function RoutingTable() {
  const t = useText()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const entries = useRoutingEntries()
  const rules = useTrafficRules().data ?? []
  const failed = useFailure(entries)
  const outbounds = useOutbounds().data ?? []
  const balancers = useBalancers().data ?? []
  const clients = useClients().data ?? []
  const configs = useConfigs().data ?? []
  const { data: report, isFetching: checkingDns } = useDnsConflicts()
  const move = useMoveEntry()
  const place = usePlaceEntry()
  const toggle = useSwitchEntry()
  const defaults = useEntryDefaults()
  const [resetOpen, setResetOpen] = useState(false)
  const may = holds(useAppSelector((state) => state.auth.user), scopes.manageRouting)
  const find = params.get("find") ?? ""
  const client = params.get("client") ?? ""
  const inbound = params.get("inbound") ?? ""
  const rule = params.get("rule") ?? ""
  const all = entries.data ?? []
  const regular = all.filter((one) => !one.isDefault)
  const number = new Map(regular.map((one, at) => [one.id, at + 1]))
  const definitions = (one: RoutingEntry) => one.criteria ?? one.ruleIds.flatMap((id) => rules.filter((definition) => definition.id === id))
  const filtered = regular.filter((one) => (client === "" || one.clients.length === 0 || one.clients.some((name) => name.toLowerCase() === client.toLowerCase()))
    && (inbound === "" || one.inbounds.length === 0 || one.inbounds.includes(inbound))
    && (rule === "" || definitions(one).some((definition) => definition.id === Number(rule)))
    && [one.name, one.outbound, ...one.clients, ...one.inbounds, ...definitions(one).flatMap((definition) => [definition.name, ...definition.targets, ...definition.dns])]
      .some((text) => text.toLowerCase().includes(find.trim().toLowerCase())))
  const shown = [...filtered, ...all.filter((one) => one.isDefault)]

  function filter(key: string, value: string) {
    const next = new URLSearchParams(params)
    if (value === "") { next.delete(key) } else { next.set(key, value) }
    setParams(next, { replace: true })
  }

  return <>
    <RoutingToolbar actions={may && entries.isSuccess && <div className="ml-auto shrink-0">
      <RowActions title={t("action.add")} disabled={defaults.isPending}
        trigger={<span className="inline-flex items-center gap-2">{t("action.add")}
          <svg viewBox="0 0 16 16" aria-hidden="true" className="size-3" fill="none" stroke="currentColor">
            <path d="m4 6 4 4 4-4" />
          </svg>
        </span>}
        actions={[
          { label: t("action.add"), onPick: () => navigate("/routing/rules/new") },
          { label: t("routing.addDefaults"), onPick: () => void defaults.mutateAsync("add").catch(() => undefined) },
          { label: t("routing.resetDefaults"), alarming: true, onPick: () => setResetOpen(true) },
        ]} />
    </div>}>
      <Pick id="table-client" caption={t("routing.client")} value={client} onChange={(value) => filter("client", value)}>
        <option value="">{t("routing.all")}</option>{clients.map((one) => <option key={one.id} value={one.name}>{one.name}</option>)}
      </Pick>
      <Pick id="table-inbound" caption={t("routing.inbound")} value={inbound} onChange={(value) => filter("inbound", value)}>
        <option value="">{t("routing.all")}</option>{configs.map((one) => <option key={one.id} value={one.name}>{one.name}</option>)}
      </Pick>
      <Pick id="table-rule" caption={t("routing.addresses")} value={rule} onChange={(value) => filter("rule", value)}>
        <option value="">{t("routing.all")}</option>{rules.map((one) => <option key={one.id} value={one.id}>{one.name}</option>)}
      </Pick>
      <Find value={find} onChange={(value) => filter("find", value)} className="min-w-0 flex-[1_1_12rem] sm:max-w-64" />
    </RoutingToolbar>
    <div className={card}>
      {failed !== null && <div className={alarmLine}><RequestProblem error={failed} /></div>}
      {entries.isPending && <div className="p-4 text-sm text-muted">{t("rules.loading")}</div>}
      {entries.data !== undefined && <Rows name="routing-entry-order" items={shown} keyOf={(one) => one.id}
        drag={may && find === "" && client === "" && inbound === "" && rule === "" ? { title: t("rules.drag"),
          canMove: (entry) => !entry.isDefault, disabled: move.isPending || place.isPending,
          onMove: (one, to) => void place.mutateAsync({ id: one.id, to: number.get(to.id) ?? 1 }).catch(() => undefined) } : undefined}
        columns={[
          { key: "place", caption: "№", width: 44, cell: (one) => one.isDefault ? "-" : number.get(one.id) },
          { key: "name", caption: t("routing.ruleName"), width: 144, lead: true, wrap: true, cell: (one) => {
            const name = one.isDefault ? t("routing.defaultRow") : one.name
            return <div>
              <div className="flex items-center gap-2 font-semibold text-ink">
                {may ? <Link to={`/routing/rules/${one.id}/edit`} className="hover:text-brand-ink">{name}</Link> : name}
                <DnsMark checking={checkingDns} findings={findingsOf(report, "rule", one.id)} view="rule" />
              </div>
              {!one.isEnabled && <div className="mt-1 text-xs text-muted">{t("rules.off")}</div>}
              {one.isEnabled && one.state.fault && <div className="mt-1 text-xs text-alarm">{t(reason(one.state.fault))}</div>}
            </div>
          } },
          { key: "rules", caption: t("routing.destination"), width: 156, wrap: true, cell: (one) => {
            if (one.isDefault) { return t("routing.otherTraffic") }
            const targets = definitions(one).flatMap((one) => one.targets)
            return targets.length === 0 ? t("routing.anyAddress") : <div className="flex flex-col gap-1 text-xs">
              {targets.slice(0, 3).map((target, at) => <div key={`${at}-${target}`}>{target}</div>)}
              {targets.length > 3 && <span className="text-muted">+{targets.length - 3}</span>}
            </div>
          } },
          { key: "source", caption: t("routing.filters"), width: 122, cell: (one) => one.isDefault ? "-" : <div className="flex flex-col gap-1 text-xs">
            {one.clients.length > 0 && <div><span className="text-muted">{t("routing.client")}: </span><Names values={one.clients} to={(name) => clientTo(name, clients)} /></div>}
            {one.inbounds.length > 0 && <div><span className="text-muted">{t("routing.inbound")}: </span><Names values={one.inbounds} to={(name) => configTo(name, configs)} /></div>}
            {one.protocol !== "any" && <div>{one.protocol === "bittorrent" ? "BitTorrent" : one.protocol.toUpperCase()}</div>}
            {one.ports.length > 0 && <div><span className="text-muted">{t("rules.ports")}: </span>{one.ports.join(", ")}</div>}
            {one.sourcePorts.length > 0 && <div><span className="text-muted">{t("rules.sourcePorts")}: </span>{one.sourcePorts.join(", ")}</div>}
            {one.clients.length === 0 && one.inbounds.length === 0 && one.protocol === "any" && one.ports.length === 0 && one.sourcePorts.length === 0 && <span className="text-muted">{t("routing.all")}</span>}
          </div> },
          { key: "processing", caption: t("routing.route"), width: 124, wrap: true, cell: (one) => {
            const to = may && one.action === "out" ? wayTo(one.outbound, outbounds, balancers) : undefined
            const connection = one.action === "out" ? outbounds.find((way) => way.name === one.outbound) : undefined
            const server = connection === undefined ? undefined : connectionRoot(connection, outbounds)
            const title = one.action === "out"
              ? connection?.kind === "local" ? `${t("rules.actionDirect")} (${one.outbound})` : server?.name ?? one.outbound
              : t(one.action === "block" ? "rules.actionBlock" : "rules.actionDirect")
            return <div className={one.action === "block" ? "text-alarm" : ""}>
              {to ? <Link to={to} className="text-brand-ink">{title}</Link> : title}
              {connection !== undefined && connection.kind !== "local" &&
                <div className="mt-1 text-xs text-muted">{connectionCaption(t, connection, one.proxyChoice)}</div>}
            </div>
          } },
          { key: "dns", caption: t("tab.dns"), width: 160, wrap: true, cell: (one) => {
            const list = definitions(one)
            const inline = may && (one.isDefault || one.criteria?.length === 1)
            return <div className="min-w-0 flex flex-col gap-3 text-xs [overflow-wrap:anywhere]">
              {list.map((definition) => {
                const choice = one.action === "block" && definition.dnsMode !== "skip"
                  ? t("routing.dnsReject")
                  : <DnsChoiceLabel rule={definition} />
                return <div key={definition.id}>
                  {list.length > 1 && <div className="mb-1 text-muted">{definition.name}</div>}
                  {inline ? <Link to={`/routing/rules/${one.id}/edit#entry-dns`} className="text-brand-ink">{choice}</Link> : choice}
                  {one.action !== "block" && <div className="mt-1 text-muted"><InlineValidation><EffectiveDns rule={definition} entry={one} /></InlineValidation></div>}
                </div>
              })}
            </div>
          } },
          { key: "actions", caption: t("rules.actions"), width: 172, tail: true, cell: (one) => may && <div className="flex items-center justify-end gap-1 [&>*]:shrink-0">
            {!one.isDefault && <>
              <Knob title={t("rules.enabled")} value={one.isEnabled} disabled={toggle.isPending}
                onChange={(on) => void toggle.mutateAsync({ id: one.id, on }).catch(() => undefined)} />
              <Move first={number.get(one.id) === 1 || move.isPending || place.isPending}
                last={number.get(one.id) === regular.length || move.isPending || place.isPending}
                upTitle={t("rules.up")} downTitle={t("rules.down")} onMove={(up) => void move.mutateAsync({ id: one.id, up }).catch(() => undefined)} />
            </>}
            <RoutingSettings onClick={() => navigate(`/routing/rules/${one.id}/edit`)} />
          </div> },
        ]} />}
    </div>
    {(move.error ?? place.error ?? toggle.error) != null && <div className="mt-2 text-sm text-alarm"><RequestProblem error={move.error ?? place.error ?? toggle.error} /></div>}
    {!resetOpen && defaults.error !== null && <div className="mt-2 text-sm text-alarm"><RequestProblem error={defaults.error} /></div>}
    {resetOpen && <Dialog title={t("routing.resetDefaults")} onClose={() => { if (!defaults.isPending) setResetOpen(false) }} actions={<>
      <button type="button" className={secondary} disabled={defaults.isPending} onClick={() => setResetOpen(false)}>{t("rules.cancel")}</button>
      <button type="button" className={danger} disabled={defaults.isPending}
        onClick={() => void defaults.mutateAsync("reset").then(() => setResetOpen(false)).catch(() => undefined)}>{t("routing.resetDefaults")}</button>
    </>}>
      {t("routing.resetDefaultsQuestion")}
      {defaults.error !== null && <div className="mt-2 text-alarm"><RequestProblem error={defaults.error} /></div>}
    </Dialog>}
    <details className="mt-5 border-t border-line pt-3"><summary className="w-fit cursor-pointer text-sm text-brand-ink">{t("tab.test")}</summary><RouteTest /></details>
    <RoutingExchange may={may} />
  </>
}


function Names({ values, to }: { values: string[]; to: (name: string) => string | undefined }) {
  return <>{values.map((name, index) => {
    const link = to(name)
    return <span key={name}>{index > 0 && ", "}{link ? <Link to={link} className="text-brand-ink">{name}</Link> : name}</span>
  })}</>
}
