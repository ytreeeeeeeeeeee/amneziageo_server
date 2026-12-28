import { Link } from "react-router-dom"
import type { DnsRouteFailure } from "@/api/dns"
import { scopes } from "@/api/scopes"
import { AdminDetails } from "@/components/AdminDetails"
import { CheckSpinner } from "@/components/CheckSpinner"
import { dnsNotice } from "@/components/dnsNotice"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function DnsRouteFailures({ failures, mayReadJournal, checking }: {
  checking: boolean
  failures: DnsRouteFailure[]
  mayReadJournal: boolean
}) {
  const t = useText()
  const mayEdit = useAppSelector((s) => holds(s.auth.user, scopes.manageRouting))
  if (failures.length === 0) {
    return null
  }

  return (
    <section aria-labelledby="service-dns-issues-heading" className="rounded-lg border border-line px-3 py-2">
      <h3 id="service-dns-issues-heading" className="text-sm font-medium text-ink">{t("dns.routeIssues")}</h3>
      <ul className="divide-y divide-line">
        {failures.map((failure) => {
          const tone = failure.severity === "warning" ? "text-warn" : "text-alarm"
          const { title, text, admin, edit, journal } = dnsNotice(t, failure, mayEdit, mayReadJournal)
          const editLabel = t("dns.openSettings")
          const logLabel = t("dns.openJournal")

          return (
            <li key={failure.key} className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1 py-2 text-sm last:pb-0">
              <div className="min-w-0 flex-[1_1_22rem] wrap-anywhere">
                <div className="text-ink">{title}</div>
                {failure.outbound && failure.outbound !== failure.source.name && (
                  <div className="text-xs text-muted">{t("dns.routeVia", { name: failure.outbound })}</div>
                )}
                <div className={tone}>{text} {checking && <CheckSpinner />}</div>
                <AdminDetails text={admin} />
              </div>
              {(edit || journal) && (
                <div className="flex flex-wrap gap-x-3 gap-y-1 text-xs text-brand-ink">
                  {edit && <Link to={edit} aria-label={editLabel + " " + title} className="hover:text-brand-lit">{editLabel}</Link>}
                  {journal && <Link to={journal} aria-label={logLabel + " " + title} className="hover:text-brand-lit">{logLabel}</Link>}
                </div>
              )}
            </li>
          )
        })}
      </ul>
    </section>
  )
}
