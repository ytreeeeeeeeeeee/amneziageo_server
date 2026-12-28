import { RequestProblem } from "@/components/RequestProblem"
import { Link, useNavigate, useSearchParams } from "react-router-dom"
import { AdminDetails } from "@/components/AdminDetails"
import { proxyIssue } from "@/components/serviceIssue"
import { useMoveProxy, useProxies } from "@/api/proxies"
import { scopes } from "@/api/scopes"
import { AppSign } from "@/components/AppMark"
import { Find } from "@/components/fields"
import { Move } from "@/components/Move"
import { RoutingSettings } from "@/components/RoutingEditor"
import { Rows } from "@/components/Rows"
import { card, primary } from "@/components/styles"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

const table = "proxies"

export function Proxies() {
  const t = useText()
  const proxies = useProxies()
  const move = useMoveProxy()
  const user = useAppSelector((s) => s.auth.user)
  const may = holds(user, scopes.manageProxies)
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const find = params.get("find") ?? ""
  const all = proxies.data ?? []
  const shown = all.filter((one) => [one.displayName ?? one.name, one.name, one.host]
    .some((value) => value.toLowerCase().includes(find.trim().toLowerCase())))

  function filter(value: string) {
    const next = new URLSearchParams(params)
    if (value === "") {
      next.delete("find")
    } else {
      next.set("find", value)
    }
    setParams(next, { replace: true })
  }

  return (
    <section className={`mt-4 ${card}`}>
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-line px-4 py-3">
        <Find value={find} onChange={filter} className="min-w-0 flex-[1_1_12rem] sm:max-w-72" />
        {may && proxies.isSuccess && (
          <button type="button" className={`ml-auto shrink-0 ${primary}`} onClick={() => navigate("/proxies/new")}>
            {t("action.add")}
          </button>
        )}
      </div>
      {proxies.error !== null && <div className="p-4 text-sm text-alarm"><RequestProblem error={proxies.error} /></div>}
      {proxies.isPending && <div className="p-4 text-sm text-muted">{t("geo.loading")}</div>}
      {proxies.data !== undefined && <Rows name={table} items={shown} keyOf={(one) => one.id}
        drag={may && find === "" ? {
          title: t("rules.drag"),
          disabled: move.isPending,
          onMove: (one, to, up) => void move.mutateAsync({ id: one.id, up, targetId: to.id }).catch(() => undefined),
        } : undefined}
        empty={all.length === 0 ? t("proxies.empty") : undefined}
        columns={[
          { key: "name", caption: t("proxies.name"), lead: true, wrap: true,
            cell: (one) => may ? <Link className="font-semibold [overflow-wrap:anywhere] hover:text-brand-ink" to={`/proxies/${one.id}/edit`}>{one.displayName || one.name}</Link>
              : <span className="[overflow-wrap:anywhere]">{one.displayName || one.name}</span> },
          { key: "transport", caption: t("proxies.transport"), cell: (one) => <span className="inline-flex items-center gap-1">{one.transport === "quic" ? "QUIC" : one.transport === "http" || one.transport === "xhttp" && one.protocolVersion === 2 ? `HTTP ${one.httpMethod}` : one.transport === "xhttp" ? "XHTTP" : "WebSocket"}{(one.transport === "http" || one.transport === "xhttp" && one.protocolVersion === 2) && one.httpMethod === "GET" && <AppSign className="size-3.5" />}</span> },
          { key: "address", caption: t("proxies.host"), wrap: true, cell: (one) => <span className="[overflow-wrap:anywhere]">
            {`${one.host.includes(":") ? `[${one.host}]` : one.host}:${one.port}/${one.path}`}
          </span> },
          { key: "enabled", caption: t("geo.enabled"), wrap: true, cell: (one) => {
            if (!one.fault) {
              return t(one.isEnabled ? "proxies.on" : "proxies.off")
            }
            const message = proxyIssue(t, one.fault)
            return (
              <span className="text-alarm">
                {message} {!may && t("admin.send")}
                <AdminDetails text={`${t("services.proxy", { name: "#" + one.id })}. ${message} ${t("services.adminProxy")}`} />
              </span>
            )
          } },
          { key: "actions", caption: t("action.settings"), width: 128, tail: true, cell: (one) => may && <div className="flex justify-end gap-1">
            <Move first={all[0]?.id === one.id || move.isPending}
              last={all.at(-1)?.id === one.id || move.isPending}
              upTitle={t("outbounds.up")} downTitle={t("outbounds.down")}
              onMove={(up) => void move.mutateAsync({ id: one.id, up }).catch(() => undefined)} />
            <RoutingSettings onClick={() => navigate(`/proxies/${one.id}/edit`)} />
          </div> },
        ]} />}
      {move.error && <div className="p-4 text-sm text-alarm"><RequestProblem error={move.error} /></div>}
    </section>
  )
}
