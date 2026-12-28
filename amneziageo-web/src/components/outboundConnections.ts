import type { DiscoveredProxy, Outbound } from "@/api/outbounds"
import { kindKey } from "@/components/routeKind"
import type { Text } from "@/i18n"

export function connectionRoot(outbound: Outbound, all: Outbound[]): Outbound {
  return all.find((one) => one.id === outbound.parentId) ?? outbound
}

export function connectionsOf(root: Outbound, all: Outbound[]): Outbound[] {
  return [root, ...all.filter((one) => one.parentId === root.id)]
}

export function connectionCaption(t: Text, outbound: Outbound, choice?: string | null): string {
  const name = outbound.parentId == null ? t("outbounds.mainConnection") : outbound.name
  const active = choice ?? outbound.discovery?.active
  if (active === "configured") { return name + " · " + t(kindKey(outbound.kind)) }
  const proxy = active ? outbound.discovery?.offers.find((one) => one.id === active) : undefined
  return name + " · " + (active ? proxy?.name ?? t("error.outboundProxyUnavailable") : t(kindKey(active === "" ? "wg" : outbound.kind)))
}

export function connectionEdit(id: number): string {
  return "/routing/channels/" + id + "/edit"
}

const transportNames: Record<string, string> = { websocket: "WebSocket", http: "HTTP", xhttp: "XHTTP", quic: "QUIC" }

export function proxyAddress(proxy: DiscoveredProxy) {
  const host = proxy.host.includes(":") ? `[${proxy.host}]` : proxy.host
  return `${host}:${proxy.port} ${transportNames[proxy.transport] ?? proxy.transport}`
}

export function proxyLabel(proxy: DiscoveredProxy) {
  return `${proxy.name} · ${proxyAddress(proxy)}`
}
