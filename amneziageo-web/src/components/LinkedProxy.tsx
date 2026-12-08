import type { DiscoveredProxy, Outbound } from "@/api/outbounds"
import { Pick } from "@/components/fields"
import { useText } from "@/i18n"

const transportNames: Record<string, string> = { websocket: "WebSocket", http: "HTTP", xhttp: "XHTTP", quic: "QUIC" }

export function proxyLabel(proxy: DiscoveredProxy) {
  const host = proxy.host.includes(":") ? `[${proxy.host}]` : proxy.host
  return `${proxy.name} · ${transportNames[proxy.transport] ?? proxy.transport} · ${host}:${proxy.port}${proxy.path ? "/" + proxy.path : ""}`
}

export function LinkedProxy({ outbound, value, onChange }: {
  outbound: Outbound
  value?: string | null
  onChange: (value: string) => void
}) {
  const t = useText()
  const current = value ?? outbound.discovery?.legacyActive ?? (outbound.kind === "ws" ? "configured" : "")
  const offers = (outbound.discovery?.offers ?? []).filter((one) => one.compatible)
  const gone = current !== "" && current !== "configured" && !offers.some((one) => one.id === current)
  if (outbound.kind === "local" || (offers.length === 0 && !gone && outbound.kind !== "ws")) { return null }

  return <Pick id={`linked-proxy-${outbound.id}`} caption={t("outbounds.activeProxy")} value={current} onChange={onChange}>
    <option value="">{t("outbounds.noProxy")}</option>
    {outbound.kind === "ws" && <option value="configured">{t("outbounds.configuredProxy")}</option>}
    {offers.map((one) => <option key={one.id} value={one.id}>{proxyLabel(one)}</option>)}
    {gone && <option value={current} disabled>{t("error.outboundProxyUnavailable")}</option>}
  </Pick>
}
