import { RequestProblem } from "@/components/RequestProblem"
import { CheckSpinner } from "@/components/CheckSpinner"
import { useState } from "react"
import { Link, useNavigate, useSearchParams } from "react-router-dom"
import { useClients } from "@/api/clients"
import { failure, useConfigs, useSwitchConfig } from "@/api/configs"
import { findingsOf, useDnsConflicts } from "@/api/dns"
import type { Config } from "@/api/configs"
import { useFailure } from "@/api/failure"
import { useOpenPort, usePortState } from "@/api/firewall"
import { scopes } from "@/api/scopes"
import { DnsMark } from "@/components/DnsMark"
import { Glyph } from "@/components/Glyph"
import { RowActions } from "@/components/RowActions"
import { Rows } from "@/components/Rows"
import { Find, Knob } from "@/components/fields"
import { AdminDetails } from "@/components/AdminDetails"
import { useOpening } from "@/components/opening"
import { alarmBar, alarmLine, card } from "@/components/styles"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function Configs() {
  const t = useText()
  const navigate = useNavigate()
  const user = useAppSelector((s) => s.auth.user)
  const [params, setParams] = useSearchParams()
  const configs = useConfigs()
  const failed = useFailure(configs)
  const clients = useClients()
  const turn = useSwitchConfig()
  const [faults, setFaults] = useState<Record<number, string>>({})
  const may = holds(user, scopes.manageInterfaces)
  const { data: report, isFetching: checkingDns } = useDnsConflicts()
  const find = params.get("find") ?? ""
  const all = configs.data ?? []
  const shown = all.filter((one) => matches(one, find))

  function put(key: string, value: string) {
    const kept = new URLSearchParams(params)

    if (value === "") {
      kept.delete(key)
    } else {
      kept.set(key, value)
    }

    setParams(kept, { replace: true })
  }

  function flip(one: Config, on: boolean) {
    setFaults((held) => ({ ...held, [one.id]: "" }))
    void turn
      .mutateAsync({ id: one.id, on })
      .catch((error: unknown) => setFaults((held) => ({ ...held, [one.id]: failure(t, error) })))
  }

  function count(one: Config): number {
    return (clients.data ?? []).filter((client) => client.configId === one.id).length
  }

  return (
    <div className={`mt-4 ${card}`}>
      {configs.isPending && failed === null && (
        <div className="px-4 py-6 text-sm text-muted">{t("configs.loading")}</div>
      )}
      {failed !== null && (
        <div className={all.length === 0 ? alarmLine : alarmBar}><RequestProblem error={failed} /></div>
      )}
      {configs.isSuccess && all.length === 0 && (
        <div className="px-4 py-6 text-sm text-muted">{t("configs.empty")}</div>
      )}

      {all.length > 0 && (
        <Rows
          name="config"
          items={shown}
          keyOf={(one) => one.id}
          tools={
            <Find value={find} onChange={(value) => put("find", value)} className="w-full wide:w-72" />
          }
          columns={[
            {
              key: "on",
              width: 60,
              caption: t("action.on"),
              cell: (one) => (
                <div className="flex max-w-56 flex-col gap-1">
                  <Knob
                    value={one.isEnabled}
                    title={one.isEnabled ? t("action.turnOff") : t("action.turnOn")}
                    disabled={!may || turn.isPending}
                    onChange={(on) => flip(one, on)}
                  />
                  {(faults[one.id] ?? "").length > 0 && <div className="text-xs text-alarm">{faults[one.id]}</div>}
                </div>
              ),
            },
            {
              key: "name",
              caption: t("configs.name"),
              sort: (one) => one.name,
              lead: true,
              body: "font-semibold text-ink",
              cell: (one) => (
                <span className="block wide:[container-type:inline-size]">
                  <span className="flex min-w-0 items-center gap-1 @max-[64px]:flex-wrap">
                    {may ? (
                      <Link to={`/interfaces/${one.id}/edit`} title={one.name} className="min-w-0 truncate hover:text-brand-ink">
                        {one.name}
                      </Link>
                    ) : (
                      <span title={one.name} className="min-w-0 truncate">{one.name}</span>
                    )}
                    {one.isDefault && (
                      <span
                        role="img"
                        aria-label={t("configs.default")}
                        title={t("configs.default")}
                        className="shrink-0 text-brand-ink"
                      >
                        <Glyph name="star" className="size-3.5" />
                      </span>
                    )}
                    <DnsMark checking={checkingDns} findings={findingsOf(report, "config", one.id)} view="config" />
                  </span>
                </span>
              ),
            },
            {
              key: "endpoint",
              width: 208,
              wrap: true,
              caption: t("configs.endpoint"),
              sort: (one) => (one.host.length > 0 ? `${one.host}:${one.listenPort}` : one.listenPort),
              cell: (one) => (
                <div className="flex flex-col gap-1">
                  <span>{one.host.length > 0 ? `${one.host}:${one.listenPort}` : one.listenPort}</span>
                  <Closed one={one} />
                </div>
              ),
            },
            {
              key: "address",
              width: 184,
              caption: t("configs.address"),
              sort: (one) => one.address.join(", "),
              cell: (one) => one.address.join(", "),
            },
            {
              key: "count",
              width: 120,
              caption: t("configs.count"),
              sort: (one) => count(one),
              cell: (one) => (
                <Link to={`/clients?config=${one.id}`} className="text-brand-ink hover:text-brand-lit">
                  {count(one)}
                </Link>
              ),
            },
            {
              key: "actions",
              width: 56,
              caption: t("configs.actions"),
              tail: true,
              cell: (one) =>
                may && (
                  <RowActions
                    title={t("configs.actions")}
                    actions={[
                      {
                        label: t("action.settings"),
                        onPick: () => navigate(`/interfaces/${one.id}/edit`),
                      },
                    ]}
                  />
                ),
            },
          ]}
        />
      )}
    </div>
  )
}

function Closed({ one }: { one: Config }) {
  const t = useText()
  const { able } = useOpening(scopes.manageInterfaces)
  const open = useOpenPort()
  const services = one.servicesPort > 0 ? one.servicesPort : one.listenPort
  const udp = usePortState(one.listenPort, one.isEnabled && !one.udpPrivate, "udp")
  const tcp = usePortState(services, one.isEnabled)
  const closed = [
    one.isEnabled && !one.udpPrivate && udp.data?.state === "closed" ? `${one.listenPort}/udp` : "",
    one.isEnabled && tcp.data?.state === "closed" ? `${services}/tcp` : "",
  ].filter((port) => port.length > 0)

  if (closed.length === 0) {
    return null
  }

  return (
    <span className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-alarm">
      <span>
        {closed.length === 2
          ? t("configs.closedBoth", { udp: closed[0], tcp: closed[1] })
          : t("configs.closedOne", { port: closed[0] })} {(udp.isFetching || tcp.isFetching) && <CheckSpinner />}
      </span>
      {!able && <span>{t("admin.send")}
        <AdminDetails text={t("configs.portClosed", { port: closed.join(", ") })} /></span>}
      {able && (
        <button
          type="button"
          disabled={open.isPending}
          onClick={() => open.mutate({ kind: "endpoint", id: one.id })}
          className="rounded-md border border-line-button bg-surface px-2 py-0.5 text-xs font-medium text-ink-soft hover:bg-hover hover:text-ink disabled:opacity-50"
        >
          {open.isPending ? t("ports.opening") : t("ports.open")}
        </button>
      )}
      {open.isError && <span><RequestProblem error={open.error} /></span>}
    </span>
  )
}

function matches(one: Config, find: string): boolean {
  const query = find.trim().toLowerCase()

  return (
    query === "" ||
    one.name.toLowerCase().includes(query) ||
    one.host.toLowerCase().includes(query) ||
    one.address.some((address) => address.toLowerCase().includes(query)) ||
    String(one.listenPort).includes(query)
  )
}
