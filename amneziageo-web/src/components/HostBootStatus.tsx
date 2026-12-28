import { useState } from "react"
import axios from "axios"
import { Link, useLocation, useNavigationType } from "react-router-dom"
import { complaint } from "@/api/auth"
import { useBootRepair, useHostBoot } from "@/api/hostBoot"
import type { BootPlan, HostBoot } from "@/api/hostBoot"
import { scopes } from "@/api/scopes"
import { AdminDetails } from "@/components/AdminDetails"
import { CheckSpinner } from "@/components/CheckSpinner"
import { CopyCommand } from "@/components/CopyCommand"
import { Dialog } from "@/components/Dialog"
import { Glyph } from "@/components/Glyph"
import { bootAdvice, bootAlert, bootIssue, bootNotice, bootStep, repairAvailable, samePlan } from "@/components/hostBootView"
import { card, primary, secondary, tool } from "@/components/styles"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function HostBootStatus({ issuesOnly = false }: { issuesOnly?: boolean }) {
  const t = useText()
  const { check, refresh } = useHostBoot()
  const report = check.data
  const user = useAppSelector((s) => s.auth.user)
  const administrator = user?.role.toLowerCase() === "admin" && user.scheme.toLowerCase() !== "apitoken" &&
    holds(user, [scopes.manageAccess, scopes.manageUpdates])

  if (issuesOnly) {
    const alert = bootAlert(t, check.isSuccess ? report : undefined, administrator)
    if (!alert || !report) {
      return null
    }

    const handoff = !administrator && bootAdvice(t, report, false)
    return (
      <section role="alert" className="min-w-0 space-y-1.5 rounded-xl border border-alarm-line bg-alarm-soft px-4 py-3 text-sm wrap-anywhere">
        <h2 className="font-semibold text-alarm">{alert.heading}</h2>
        {alert.details.map((detail) => <p key={detail}>{detail}</p>)}
        {alert.impact && <p>{alert.impact}</p>}
        <p>{alert.guidance}</p>
        {handoff && <AdminDetails text={handoff.text} />}
        <Link
          to="/settings/diagnostics?tab=boot"
          state={alert.review ? { reviewBootPlan: true } : null}
          className={`mt-1.5 ${tool}`}
        >
          {t(alert.review ? "hostBoot.alert.openPlan" : "hostBoot.alert.openDiagnostics")}
        </Link>
      </section>
    )
  }

  const updating = report?.state === "updating" || report?.state === "repairing"
  const critical = report?.state === "bootRisk" && !report.reasons.includes("fallback")
  const frame = critical ? "rounded-xl border border-alarm-line bg-alarm-soft" : card

  return (
    <section className={`mt-4 min-w-0 space-y-2 px-4 py-3 text-sm wrap-anywhere ${frame}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-semibold text-ink">{t("diagnostics.boot")}</h2>
        <button type="button" className={tool} disabled={check.isFetching || updating} onClick={() => void refresh()}>
          {check.isFetching ? <CheckSpinner /> : <Glyph name="refresh" className="size-3.5" />}
          {t("hostBoot.check")}
        </button>
      </div>
      {check.isError && (
        <div role="alert" className="text-alarm">
          {t("hostBoot.checkFailed")}
          <AdminDetails text={t("hostBoot.issue.checkFailed") + " " + t("hostBoot.alert.recheck")} />
        </div>
      )}
      {check.isPending && <CheckSpinner />}
      {report && !(check.isError && report.state === "ready") && (
        <>
          <Status report={report} mayRepair={administrator && !check.isError} />
          <Repair report={report} stale={check.isError} administrator={administrator} />
        </>
      )}
    </section>
  )
}

function Status({ report, mayRepair }: { report: HostBoot; mayRepair: boolean }) {
  const t = useText()
  const { state, current, next, target, step, error } = report
  const { heading, impact, advice } = bootNotice(report)
  const tone = state === "ready" ? "text-good" :
    impact === "hostBoot.bootImpact" ? "text-alarm" :
    state === "vpnRisk" || heading === "hostBoot.fallback" ? "text-warn" : "text-muted"
  const handoff = bootAdvice(t, report, mayRepair)

  return (
    <div className="space-y-1.5" role="status">
      <p className={`flex items-center gap-2 font-medium ${tone}`}>
        {(state === "repairing" || state === "updating") && <CheckSpinner />}
        {t(heading)}
      </p>
      {impact && <p>{t(impact)}</p>}
      {advice && <p>{t(advice)}</p>}
      {error && <p className="text-alarm">{t("hostBoot.repairProblem")}</p>}
      {handoff && (
        <>
          <p>{handoff.message}</p>
          <AdminDetails text={handoff.text}>
            {mayRepair && report.state === "unavailable" && report.reasons.includes("container") && (
              <>
                <CopyCommand command="sudo amneziageo-server boot-check" />
                <CopyCommand command="sudo amneziageo-server boot-repair" />
              </>
            )}
          </AdminDetails>
        </>
      )}
      {!handoff && (current || next || target) && (
        <dl className="flex flex-wrap gap-x-6 gap-y-1 text-xs">
          <div>
            <dt className="text-muted">{t("hostBoot.current")}</dt>
            <dd>{current || t("hostBoot.undetermined")}</dd>
          </div>
          <div>
            <dt className="text-muted">{t("hostBoot.next")}</dt>
            <dd>{next || t("hostBoot.undetermined")}</dd>
          </div>
          {target && target !== next && (
            <div>
              <dt className="text-muted">{t("hostBoot.target")}</dt>
              <dd>{target}</dd>
            </div>
          )}
        </dl>
      )}
      {step && state === "repairing" && (
        <p>
          {report.plan.includes(step) && <span className="mr-2 text-muted">{report.plan.indexOf(step) + 1} / {report.plan.length}</span>}
          {bootStep(t, step)}
        </p>
      )}
    </div>
  )
}

function Repair({ report, stale, administrator }: { report: HostBoot; stale: boolean; administrator: boolean }) {
  const t = useText()
  const repair = useBootRepair()
  const allowed = administrator && !stale && repairAvailable(report)
  const navigation = useNavigationType()
  const request = useLocation().state as { reviewBootPlan?: boolean } | null
  const [review, setReview] = useState<BootPlan | null>(() =>
    allowed && navigation === "PUSH" && request?.reviewBootPlan === true
      ? { target: report.target, plan: report.plan } : null)
  const changed = review && (!allowed || !samePlan(review, report))
  const code = axios.isAxiosError(repair.error) ? repair.error.response?.data?.error : undefined

  function start() {
    if (review && !changed && !repair.isPending) {
      repair.mutate(review)
      setReview(null)
    }
  }

  return (
    <>
      {repair.isError && report.state !== "ready" && report.state !== "repairing" && (
        <p role="alert" className="text-alarm">
          {code === "planChanged" || code === "busy" ? bootIssue(t, code) : t(complaint(repair.error))}
        </p>
      )}
      {(allowed || repair.isPending) && (
        <button type="button" className={tool} disabled={repair.isPending}
          onClick={() => setReview({ target: report.target, plan: report.plan })}>
          {repair.isPending && <CheckSpinner />}
          {t(repair.isPending ? "hostBoot.repairing" : "hostBoot.repair")}
        </button>
      )}
      {review && (
        <Dialog
          title={t("hostBoot.confirm", { target: review.target })}
          onClose={() => setReview(null)}
          actions={
            <>
              <button type="button" className={secondary} onClick={() => setReview(null)}>
                {t("settings.cancel")}
              </button>
              <button type="button" className={primary} disabled={!!changed || repair.isPending} onClick={start}>
                {t("hostBoot.apply")}
              </button>
            </>
          }
        >
          <ol className="mb-3 list-decimal space-y-1 pl-5">
            {review.plan.map((action) => <li key={action}>{bootStep(t, action)}</li>)}
          </ol>
          <p>{t("hostBoot.keep")}</p>
          {changed && <p role="alert" className="mt-2 text-alarm">{t("hostBoot.issue.planChanged")}</p>}
        </Dialog>
      )}
    </>
  )
}
