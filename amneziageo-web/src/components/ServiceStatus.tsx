import { RequestProblem } from "@/components/RequestProblem"
import { Link } from "react-router-dom"
import { useComponents, useEmbedded } from "@/api/components"
import { ComponentStatus } from "@/components/ComponentStatus"
import { federationRoles } from "@/components/federationWords"
import { CopyCommand } from "@/components/CopyCommand"
import { AdminDetails } from "@/components/AdminDetails"
import { FirewallWarnings } from "@/components/FirewallWarning"
import { firewallCheck } from "@/components/firewallNotice"
import { useOpening } from "@/components/opening"
import { serviceIssue, serviceReference } from "@/components/serviceIssue"
import { useConfigs } from "@/api/configs"
import type { Config } from "@/api/configs"
import { useFailure } from "@/api/failure"
import { CheckSpinner } from "@/components/CheckSpinner"
import { Glyph } from "@/components/Glyph"
import { rechecking, useCheckServices, useServices } from "@/api/overview"
import type { ServiceFault, ServiceHealth } from "@/api/overview"
import { scopes } from "@/api/scopes"
import { DnsRouteFailures } from "@/components/DnsRouteFailures"
import { serviceInstalled, serviceTitle } from "@/components/serviceWords"
import { card } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import type { Text, TextKey } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

const serviceParts: Record<string, TextKey> = {
  hello: "services.partHello",
  speed: "services.partSpeed",
  websocket: "services.partWebSocket",
  subscription: "services.partSubscription",
}

const serviceRow =
  "grid grid-cols-[14px_minmax(110px,22%)_minmax(0,1fr)_auto] items-baseline gap-x-2.5 gap-y-1 py-2 text-sm max-sm:grid-cols-[14px_minmax(0,1fr)_auto]"

const serviceLine = "col-start-3 wrap-anywhere max-sm:col-span-2 max-sm:col-start-2"

const serviceLink = "col-start-4 row-start-1 text-xs text-brand-ink hover:text-brand-lit max-sm:col-start-3"

export function ServiceStatus({ issuesOnly = false }: { issuesOnly?: boolean }) {
  const t = useText()
  const language = useLanguage()
  const user = useAppSelector((s) => s.auth.user)
  const query = useServices(true)
  const check = useCheckServices()
  const failed = useFailure(query)
  const report = query.data
  const busy = check.isPending || !!report?.checking?.length
  const embedded = useEmbedded()
  const reported = report?.services.filter((one) => serviceInstalled(one.kind, embedded)) ?? []
  const configs = useConfigs(holds(user, scopes.manageInterfaces) && reported.some((one) => one.kind === "endpoint")).data ?? []
  const { able } = useOpening(scopes.manageInterfaces)

  function firewallDestination(name: string) {
    const config = configs.find((one) => one.name === name)
    return able && config?.isEnabled ? `/interfaces/${config.id}/edit#vpn-firewall` : undefined
  }

  const dnsFailures = embedded("amnezia") ? report?.dnsFailures ?? [] : []
  const services = issuesOnly
    ? reported.filter((one) => one.faults.length > 0 || one.notes.length > 0 || (one.kind === "dns" && dnsFailures.length > 0))
    : report && report.panelPort > 0 && !reported.some((one) => one.kind === "panel")
      ? [panelService(report.panelPort, report.checked), ...reported]
      : reported

  const refresh = (
    <button type="button" className="inline-flex items-center gap-1.5 rounded px-2 py-1 text-xs text-brand-ink hover:bg-hover"
      onClick={() => check.mutate()} disabled={check.isPending} aria-busy={busy}>
      {busy ? <CheckSpinner /> : <Glyph name="refresh" className="size-3.5" />}
      {t(busy ? "services.checking" : "services.check")}
    </button>
  )

  if (issuesOnly && services.length === 0 && dnsFailures.length === 0 && failed === null && !check.isError) {
    return <div className="-my-2 flex justify-end">{refresh}</div>
  }

  return (
    <section
      id={issuesOnly ? "service-issues" : undefined}
      aria-labelledby={issuesOnly ? "service-issues-heading" : undefined}
      aria-label={issuesOnly ? undefined : t("services.title")}
      className={issuesOnly ? "scroll-mt-18" : "mt-4"}
    >
      <div className={`px-4 py-3 ${card}`}>
        <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
          {issuesOnly && (
            <h2 id="service-issues-heading" className="text-sm font-medium text-ink">
              <Link to="/settings/diagnostics?tab=services" className="hover:text-brand-ink hover:underline">
                {t("services.issues")}
              </Link>
            </h2>
          )}
          <div className="ml-auto flex items-center gap-2">
            {report?.checked && (
              <span className="ml-auto text-xs text-faint">
                {t("services.checked", { time: new Date(report.checked).toLocaleTimeString(language) })}
              </span>
            )}
            {refresh}
          </div>
        </div>
        {!issuesOnly && <LocalServices />}
        {check.isError && <div role="alert" className="text-sm text-alarm">{t("services.checkFailed")}</div>}
        {failed !== null && (
          <div className="flex flex-wrap items-baseline justify-between gap-2 py-2 text-sm text-alarm" role="alert">
            <span><RequestProblem error={failed} /></span>
            {issuesOnly && (
              <Link to="/settings/diagnostics?tab=services" className="text-xs text-brand-ink hover:text-brand-lit">
                {t("services.title")}
              </Link>
            )}
          </div>
        )}

        {services.length > 0 ? (
          <div className="mt-1 divide-y divide-line">
            {services.map((one) => (
              <Service
                key={`${one.kind}:${one.proxyId ?? one.name}`}
                one={one}
                destination={firewallDestination}
                checking={check.isPending || rechecking(report, one.kind)}
                to={serviceTarget(one, configs, (scope) => holds(user, scope), issuesOnly)}
              />
            ))}
          </div>
        ) : !issuesOnly && failed === null && dnsFailures.length === 0 && (
          <div className="text-sm text-muted">
            {report?.checked ? t("services.empty") : t("page.loading")}
          </div>
        )}
        {dnsFailures.length > 0 && (
          <div className="mt-2">
            <DnsRouteFailures checking={check.isPending || rechecking(report, "routes")} failures={dnsFailures} mayReadJournal={holds(user, scopes.manageAccess)} />
          </div>
        )}
      </div>
    </section>
  )
}

function LocalServices() {
  const t = useText()
  const catalog = useComponents()
  const roles = ["amnezia", "updates", "subscriptions", "proxy"] as const
  const paths = { amnezia: "/", updates: "/updates", subscriptions: "/subscriptions", proxy: "/proxies" }

  if (catalog.error) {
    return <p role="alert" className="text-sm text-alarm"><RequestProblem error={catalog.error} /></p>
  }

  return (
    <dl className="mt-1 grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-4">
      {roles.map((role) => {
        const info = catalog.data?.[role]
        return info?.installed && (
          <div key={role} className="flex flex-wrap items-baseline justify-between gap-x-3 rounded-lg bg-hover px-3 py-2 text-sm">
            <dt><Link to={paths[role]} className="text-brand-ink hover:underline">{t(federationRoles[role])}</Link></dt>
            <dd><ComponentStatus role={role} component={info} /></dd>
          </div>
        )
      })}
    </dl>
  )
}

function panelService(port: number, checked: string | null): ServiceHealth {
  return {
    kind: "panel",
    name: "",
    ports: [{ protocol: "tcp", port }],
    shared: false,
    parts: [],
    faults: [],
    notes: [],
    until: null,
    since: checked ?? "",
  }
}

function serviceTarget(one: ServiceHealth, configs: Config[], may: (scope: string) => boolean, issuesOnly: boolean): string | null {
  switch (one.kind) {
    case "panel":
      return may(scopes.manageAccess) ? "/settings/server" : null
    case "subscription":
      return may(scopes.manageAccess) ? "/subscriptions" : null
    case "certificate":
      return may(scopes.manageAccess) ? "/settings/certificates" : null
    case "updates":
      return may(scopes.manageAccess) && may(scopes.manageClientUpdates) ? "/updates" : null
    case "dns": {
      const closed = one.faults.some((fault) => fault.code === "resolver-down")
        || one.notes.some((note) => note.code === "ufw-dns-closed")
      return may(scopes.manageRouting) && (!issuesOnly || closed) ? "/routing/dns" : null
    }
    case "proxy":
      return typeof one.proxyId === "number" && may(scopes.manageProxies) ? `/proxies/${one.proxyId}/edit` : null
    case "endpoint": {
      const config = configs.find((item) => item.name === one.name)

      return config !== undefined && may(scopes.manageInterfaces) ? `/interfaces/${config.id}/edit` : null
    }
    default:
      return null
  }
}

function Service({ one, to, checking, destination }: {
  checking: boolean
  one: ServiceHealth
  to: string | null
  destination: (name: string) => string | undefined
}) {
  const t = useText()
  const language = useLanguage()
  const down = one.faults.length > 0
  const tone = down ? "bg-alarm" : one.notes.length > 0 ? "bg-warn" : "bg-good"
  const title = serviceTitle(one, t)
  const facts = serviceFacts(one, t, language)
  const checks = one.notes.map(firewallCheck).filter((path) => path !== undefined)
  const notes = one.notes.filter((note) => !firewallCheck(note))
  const onlyFirewall = !down && checks.length > 0 && !notes.length
  const reference = serviceReference(one, t)

  function issue(fault: ServiceFault) {
    const { message, advice, command } = serviceIssue(t, language, fault, one.shared)
    const details = [reference, message, advice].filter(Boolean).join("\n")
    return (
      <div key={fault.code + ":" + fault.detail}>
        {message} {(!to || command) && t("admin.send")} {checking && <CheckSpinner />}
        <AdminDetails text={details}>{command && <CopyCommand command={command} />}</AdminDetails>
      </div>
    )
  }

  return (
    <div className={serviceRow}>
      <span className={`size-2 mt-1.5 self-start rounded-full ${tone}`} />
      <span className="truncate text-ink" title={title}>
        {title}
      </span>
      {to !== null && !onlyFirewall && (
        <Link to={to} className={serviceLink}>
          {t("services.change")}
        </Link>
      )}
      {facts !== "" && !onlyFirewall && <span className={`text-muted ${serviceLine}`}>{facts}</span>}
      {down && (
        <div className={`text-alarm ${serviceLine}`}>
          <div className="text-xs text-muted">{t("services.down", { time: moment(one.since, language) })}</div>
          {one.faults.map(issue)}
        </div>
      )}
      {notes.length > 0 && <div className={`text-warn ${serviceLine}`}>{notes.map(issue)}</div>}
      {checks.length > 0 && (
        <div className={serviceLine}>
          <FirewallWarnings checks={checks} checking={checking} destination={destination} />
        </div>
      )}
    </div>
  )
}

function serviceFacts(one: ServiceHealth, t: Text, language: string): string {
  if (one.kind === "certificate") {
    return one.until !== null && one.faults.length === 0 ? t("services.until", { date: day(one.until, language) }) : ""
  }

  const ports = one.ports.map((port) => `${port.protocol} ${port.port}`)
  const place = ports.length > 0 ? ports.join(", ") : one.kind === "subscription" ? t("services.onEndpoints") : ""
  const parts = one.kind === "dns" && one.faults.length === 0 ? [t("dns.running")] : one.parts.map((part) => {
    return Object.hasOwn(serviceParts, part) ? t(serviceParts[part]) : ""
  })

  return [place, parts.filter(Boolean).join(", ")].filter((piece) => piece !== "").join(" · ")
}

function day(value: string, language: string): string {
  return new Date(value).toLocaleDateString(language)
}

function moment(value: string, language: string): string {
  const at = new Date(value)
  const clock = at.toLocaleTimeString(language, { hour: "2-digit", minute: "2-digit" })

  return at.toDateString() === new Date().toDateString() ? clock : `${at.toLocaleDateString(language)} ${clock}`
}
