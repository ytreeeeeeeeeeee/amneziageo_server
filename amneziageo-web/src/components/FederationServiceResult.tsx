import type { ReactNode } from "react"
import { Glyph } from "@/components/Glyph"
import type { GlyphName } from "@/components/Glyph"
import type { FederationCatalog, FederationCatalogItem, FederationPeer, FederationRole, RoleDirection } from "@/api/federation"
import { AdminDetails } from "@/components/AdminDetails"
import { federationRoles, federationServiceResult } from "@/components/federationWords"
import { label } from "@/components/styles"
import { bytes } from "@/format"
import { useLanguage, useText } from "@/i18n"

export function PeerRow({ title, icon, children }: { title: string, icon: GlyphName, children: ReactNode }) {
  return <div className="grid min-w-0 gap-4 p-4 @lg:p-5 @4xl:grid-cols-[19%_minmax(0,1fr)] @4xl:gap-6 @4xl:p-6">
    <h2 className="flex items-start gap-2.5 text-sm font-semibold text-ink">
      <Glyph name={icon} className="mt-0.5 size-4 shrink-0 text-muted" />
      {title}
    </h2>
    <div className="min-w-0">{children}</div>
  </div>
}

export function PeerFields({ children }: { children: ReactNode }) {
  return <div className="grid gap-4 text-sm text-ink @2xl:grid-cols-[1fr_1fr_1.08fr] @2xl:gap-0 @2xl:divide-x @2xl:divide-line
    [&>*]:min-w-0 @2xl:[&>*:not(:first-child)]:pl-5 @2xl:[&>*:not(:last-child)]:pr-5">
    {children}
  </div>
}

export function FederationServiceResult({ peer, service }: { peer: FederationPeer, service: RoleDirection }) {
  const t = useText()
  const language = useLanguage()
  const { lastSuccessAt, error, summary, subscriptions, profiles, catalog } = federationServiceResult(peer, service)
  const countText = (what: "subscriptions" | "profiles", count: number) => {
    const form = new Intl.PluralRules(language).select(count)
    return t(`federation.${what}${form === "one" ? "One" : form === "few" ? "Few" : "Many"}`, { count })
  }
  const counts = [
    subscriptions == null ? null : countText("subscriptions", subscriptions),
    profiles == null ? null : countText("profiles", profiles),
  ].filter(Boolean)

  return <>
    <div>
      <div className={label} title={t("federation.lastSuccess")}>{t("federation.lastSync")}</div>
      <div className="mt-1 font-medium tabular-nums">{lastSuccessAt ? new Date(lastSuccessAt).toLocaleString(language) : t("federation.noExchangeDate")}</div>
    </div>
    <div>
      <div className={label}>{t(error ? "federation.error" : counts.length ? "federation.received" : "federation.result")}</div>
      <div className="mt-1 wrap-anywhere" aria-live="polite">
        {error ? <span className="text-alarm">
          {t(error)}. {t("federation.exchangeHelp")}
          <AdminDetails text={[t(federationRoles[service.role]), t(error),
            t(error === "federation.copiesFailed" ? "federation.checkCopies" : "federation.checkExchange")].join("\n")} />
        </span> : <>
          {counts.length > 0 ? <span className="font-medium">{counts.join(" · ")}</span>
            : (!catalog?.available || catalog.role === "subscriptions") && t(summary)}
          {catalog?.available && <Catalog catalog={catalog} />}
        </>}
      </div>
    </div>
  </>
}

function Catalog({ catalog }: { catalog: FederationCatalog }) {
  const t = useText()
  const { items, role } = catalog
  if (role === "subscriptions") {
    const endpoint = items[0] && catalogEndpoint(items[0], role)
    return endpoint ? <div className="mt-1 text-xs text-muted [overflow-wrap:anywhere]">{endpoint}</div> : null
  }

  const caption = t(role === "updates" ? "federation.updateEntries" : role === "proxy" ? "federation.proxyEntries" : "federation.vpnEntries",
    { count: items.length })
  if (items.length === 0) { return <div>{caption}</div> }
  return <details>
    <summary className="cursor-pointer text-brand-ink hover:underline">{caption}</summary>
    <ul className="mt-1 max-h-48 divide-y divide-line overflow-y-auto">
      {items.map((item) => <CatalogItem key={item.id} item={item} role={role} />)}
    </ul>
  </details>
}

function CatalogItem({ item, role }: { item: FederationCatalogItem, role: FederationRole }) {
  const t = useText()
  if (role === "updates") {
    const details = [item.channel, item.platform, item.architecture, item.bytes == null ? null : bytes(t, item.bytes)]
      .filter(Boolean).join(" · ")
    return <li className="flex flex-wrap justify-between gap-x-4 gap-y-1 py-1 text-sm [overflow-wrap:anywhere]">
      <span className="font-medium text-ink">{item.version}</span>
      <span className="text-muted">{details}</span>
    </li>
  }

  const endpoint = catalogEndpoint(item, role)
  return endpoint && <li className="py-1 text-sm text-ink [overflow-wrap:anywhere]">{endpoint}</li>
}

function catalogEndpoint(item: FederationCatalogItem, role: FederationRole) {
  const { address, port } = item
  if (port == null) { return address }
  if (!address) { return role === "subscriptions" ? `HTTPS · ${port}` : null }
  const host = address.includes(":") && !address.includes("://") && !address.startsWith("[") ? `[${address}]` : address
  return [item.transport, `${host}:${port}`].filter(Boolean).join(" · ")
}
