import { RequestProblem } from "@/components/RequestProblem"
import { useFailure } from "@/api/failure"
import { usePanelCertificate, useRenewPanelCertificate } from "@/api/panel"
import { card, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"

export function PanelCertificateCard() {
  const t = useText()
  const language = useLanguage()
  const certificate = usePanelCertificate()
  const renewal = useRenewPanelCertificate()
  const failed = useFailure(certificate)
  const leaf = certificate.data?.certificates[0]
  const until = leaf && new Date(leaf.notAfter)
  const remaining = until && until.getTime() - certificate.dataUpdatedAt
  const days = remaining === undefined ? undefined : Math.ceil(remaining / 86400000)
  const expired = remaining !== undefined && remaining <= 0

  return (
    <section className={`space-y-3 p-4 ${card}`} aria-labelledby="dashboard-certificate-title">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="dashboard-certificate-title" className="text-sm font-semibold text-ink">{t("certificate.current")}</h2>
        {failed === null && certificate.data?.canRenew && (
          <button type="button" className={secondary} disabled={renewal.isPending} onClick={() => renewal.mutate()}>
            {t(renewal.isPending ? "certificate.renewing" : "certificate.renew")}
          </button>
        )}
      </div>
      {failed !== null ? (
        <p className="text-sm text-alarm" role="alert"><RequestProblem error={failed} /></p>
      ) : certificate.data === undefined ? (
        <p className="text-sm text-muted">{t("page.loading")}</p>
      ) : leaf && until && days !== undefined ? (
        <dl className="grid gap-3 text-sm sm:grid-cols-2 lg:grid-cols-4">
          <div className="min-w-0">
            <dt className="text-xs text-muted">{t("certificate.domain")}</dt>
            <dd className="break-all text-ink">{leaf.name || leaf.subject}</dd>
          </div>
          <div className="min-w-0">
            <dt className="text-xs text-muted">{t("certificate.issuer")}</dt>
            <dd className="break-words text-ink">{leaf.issuer}</dd>
          </div>
          <div>
            <dt className="text-xs text-muted">{t("certificate.notAfter")}</dt>
            <dd className="text-ink">{until.toLocaleString(language)}</dd>
          </div>
          <div>
            <dt className="text-xs text-muted">{t("certificate.remaining")}</dt>
            <dd className={expired ? "text-alarm" : "text-ink"}>
              {expired ? t("certificate.expired") : days}
            </dd>
          </div>
        </dl>
      ) : (
        <p className="text-sm text-muted">{t("certificate.none")}</p>
      )}
      {renewal.isError && <p className="text-sm text-alarm" role="alert"><RequestProblem error={renewal.error} /></p>}
      {renewal.isSuccess && (
        <p className="text-sm text-ink" role="status">{t(renewal.data.renewed ? "certificate.renewed" : "certificate.unchanged")}</p>
      )}
    </section>
  )
}
