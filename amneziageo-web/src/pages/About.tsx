import { Fragment } from "react"
import { Link } from "react-router-dom"
import { useEmbedded } from "@/api/components"
import { useVersions } from "@/api/diagnostics"
import { useHealth } from "@/api/health"
import { useOverview } from "@/api/overview"
import { scopes } from "@/api/scopes"
import { useTerms } from "@/api/terms"
import { useCrumbs } from "@/components/crumbs"
import { card } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { legalNames } from "@/legal"
import type { LegalName } from "@/legal"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

const source = "https://github.com/bor-project/amneziageo_server"
const details = "grid grid-cols-[minmax(0,7rem)_minmax(0,1fr)] gap-x-4 wrap-anywhere sm:grid-cols-[10rem_minmax(0,1fr)]"

const links: Record<LegalName, TextKey> = {
  terms: "info.termsLink",
  privacy: "info.privacyLink",
  "third-party": "info.thirdPartyLink",
}

export function About() {
  const t = useText()
  useCrumbs([{ label: t("info.title") }])

  return (
    <>
      <h1 className="text-2xl leading-10 font-semibold tracking-[-0.02em]">{t("info.title")}</h1>
      <AboutContent />
    </>
  )
}

export function AboutContent() {
  const t = useText()
  const language = useLanguage()
  const last = useTerms().data?.last

  return (
    <div className="mt-4 flex max-w-[45rem] flex-col gap-4">
      <Versions />

      <div className={`${card} ${details} gap-y-3 p-5 text-sm`}>
        <span className="text-muted">{t("info.license")}</span>
        <span>{t("info.licenseValue")}</span>
        <span className="text-muted">{t("info.terms")}</span>
        <span>
          {last
            ? t("info.accepted", {
                version: last.version,
                date: new Date(last.acceptedUtc).toLocaleDateString(language),
                login: last.login,
              })
            : t("info.notAccepted")}
        </span>
        <span className="text-muted">{t("info.updates")}</span>
        <span>{t("info.updatesText")}</span>
      </div>

      <div className="flex flex-col items-start gap-1.5 text-sm">
        {legalNames.map((name) => (
          <Link key={name} to={`/about/${name}`} className="text-brand hover:underline">
            {t(links[name])}
          </Link>
        ))}
        <a href={source} target="_blank" rel="noreferrer" className="text-brand hover:underline">
          {t("info.source")}
        </a>
      </div>
    </div>
  )
}

function Versions() {
  const t = useText()
  const panel = useHealth().data?.version ?? "-"
  const embedded = useEmbedded()
  const user = useAppSelector((state) => state.auth.user)
  const showTunnel = embedded("amnezia") && holds(user, scopes.readState)
  const overview = useOverview(showTunnel, false)
  const tunnel = overview.data?.tunnel
  const canRead = holds(user, scopes.manageAccess)
  const versions = useVersions(canRead)
  const known = versions.data
  const rows: [string, string][] = [[t("diagnostics.panel"), panel]]
  if (showTunnel) {
    rows.push([t("diagnostics.amneziawg"), tunnel === undefined ? "-" : tunnel.loaded ? tunnel.version : t("diagnostics.missing")])
  }
  if (canRead) {
    rows.push(
      [t("diagnostics.runtime"), known?.runtime ?? "-"],
      [t("diagnostics.system"), known?.distribution ?? "-"],
      [t("diagnostics.kernel"), known?.kernel ?? "-"],
    )
    if (embedded("proxy")) {
      rows.push([t("diagnostics.wstunnel"), known === undefined ? "-" : known.wstunnel || t("diagnostics.missing")])
    }
  }

  return (
    <section className={`${card} p-5 text-sm`}>
      <h2 className="font-semibold text-ink-soft">{t("diagnostics.versions")}</h2>
      {((canRead && versions.isError) || (showTunnel && overview.isError)) && (
        <p role="alert" className="mt-2 text-alarm">{t("diagnostics.versionFailed")}</p>
      )}
      <dl className={`${details} mt-3 gap-y-2`}>
        {rows.map(([caption, value]) => (
          <Fragment key={caption}>
            <dt className="text-muted">{caption}</dt>
            <dd>{value}</dd>
          </Fragment>
        ))}
      </dl>
    </section>
  )
}
