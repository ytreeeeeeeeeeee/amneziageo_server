import { Link } from "react-router-dom"
import type { FederationRole, ServerSummary } from "@/api/federation"
import type { RoutingPageState } from "@/components/routingReturn"
import { federationLinkState } from "@/components/federationWords"
import { primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"

export function LinkedServerActions({ role, mayPair, mayImport = false }: {
  role?: FederationRole
  mayPair: boolean
  mayImport?: boolean
}) {
  const t = useText()
  if (!mayPair && !mayImport) { return null }

  const routing = role === "amnezia"
  const base = routing ? "/routing/channels/invitations" : "/settings/servers"
  const search = role ? `?role=${role}` : ""
  return <div className="ml-auto flex min-w-0 flex-wrap justify-end gap-2 text-center max-sm:w-full max-sm:flex-col sm:max-lg:*:px-2">
    {mayImport && <Link to="/routing/channels/new" className={mayPair ? secondary : primary}
      state={routing ? undefined : { fromServerSettings: true } satisfies RoutingPageState}>
      {t("federation.importConfig")}
    </Link>}
    {mayPair && <>
      <Link to={`${base}/new${search}`} className={secondary}>{t("federation.createInvitation")}</Link>
      <Link to={`${base}/apply${search}`} className={primary}>{t("federation.applyInvitation")}</Link>
    </>}
  </div>
}

export function LinkStatus({ peer }: { peer: ServerSummary }) {
  const t = useText()
  const state = federationLinkState(peer)
  return <span className={state.color}>{t(state.text)}</span>
}

export function OpenPanel({ address }: { address: string }) {
  const t = useText()
  if (!URL.canParse(address)) { return null }
  const link = new URL(address)
  if (link.protocol !== "https:" || link.username || link.password || link.search || link.hash) { return null }
  return <a href={link.href} target="_blank" rel="noopener noreferrer" referrerPolicy="no-referrer"
    className="inline-flex shrink-0 items-center gap-1 text-sm font-medium text-brand-ink hover:underline">
    {t("servers.open")}
    <svg aria-hidden="true" viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.5" className="size-3.5">
      <path d="M6 3H3v10h10v-3M8 3h5v5M13 3 6 10" />
    </svg>
  </a>
}
