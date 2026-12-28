import { Link } from "react-router-dom"
import { useEmbedded } from "@/api/components"
import { serviceInstalled } from "@/components/serviceWords"
import { CheckSpinner } from "@/components/CheckSpinner"
import { rechecking, useServiceEvents, useServices } from "@/api/overview"
import { scopes } from "@/api/scopes"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function ServicesAlert() {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const enabled = holds(user, scopes.readState)
  useServiceEvents(enabled)
  const report = useServices(enabled).data
  const embedded = useEmbedded()
  const failures = report?.services.filter((one) => one.faults.length > 0 && serviceInstalled(one.kind, embedded)) ?? []
  const down = failures.length
  const checking = failures.some((one) => rechecking(report, one.kind))
  const checkingRoutes = rechecking(report, "routes")

  const routes = embedded("amnezia") ? report?.dnsFailures ?? [] : []
  const dns = routes.length
  const dnsErrors = routes.filter((one) => one.severity === "error").length

  if (!enabled) {
    return null
  }

  return (
    <>
      {down > 0 && <Alert checking={checking} count={down} title={t("services.alert", { count: down })} />}
      {dnsErrors > 0
        ? <Alert checking={checkingRoutes} count={dnsErrors} title={t("services.dnsAlert", { count: dnsErrors })} />
        : dns > 0 && <Alert checking={checkingRoutes} count={dns} title={t("services.dnsWarning", { count: dns })} warning />}
    </>
  )
}

function Alert({ count, title, checking, warning = false }: { checking: boolean; count: number; title: string; warning?: boolean }) {
  const tone = warning ? "border-warn bg-warn-soft text-warn" : "border-alarm-line bg-alarm-soft text-alarm"

  return (
    <Link to="/settings/diagnostics?tab=services" title={title} aria-label={title}
      className={`flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-medium ${tone}`}>
      {checking ? <CheckSpinner /> : <Mark />}
      <span className="max-sm:hidden">{title}</span>
      <span className="sm:hidden">{count}</span>
    </Link>
  )
}

function Mark() {
  return (
    <svg viewBox="0 0 24 24" className="size-4" fill="none" stroke="currentColor" strokeWidth="1.8">
      <circle cx="12" cy="12" r="8.5" />
      <path d="M12 7.5v5.5M12 16.5v.01" strokeLinecap="round" />
    </svg>
  )
}
