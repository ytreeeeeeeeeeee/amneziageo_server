import type { FederationDirection, FederationExchange, FederationLink, FederationPeer, FederationRole, RoleDirection, ServerSummary } from "@/api/federation"
import type { TextKey } from "@/i18n"

export const federationRoles: Record<FederationRole, TextKey> = {
  amnezia: "federation.amnezia",
  updates: "components.updates",
  subscriptions: "components.subscriptions",
  proxy: "proxies.title",
}

export const federationDirections: Record<FederationDirection, TextKey> = {
  send: "federation.send",
  receive: "federation.receive",
  both: "federation.both",
}

const exchangeErrors = new Map<string, TextKey>([
  ["unauthorized", "federation.exchangeUnauthorized"],
  ["invalid", "federation.exchangeInvalid"],
  ["unavailable", "federation.exchangeUnavailable"],
  ["unreachable", "federation.exchangeUnreachable"],
  ["service-unavailable", "federation.serviceUnavailable"],
  ["replica-failed", "federation.copiesFailed"],
])

export function federationExchangeStatus(exchange: Pick<FederationExchange, "enabled" | "lastSuccessAt" | "error"> | undefined): TextKey {
  if (!exchange?.enabled) { return "federation.exchangeLegacy" }
  if (exchange.error) { return exchangeErrors.get(exchange.error) ?? "federation.exchangeUnavailable" }
  return exchange.lastSuccessAt ? "federation.exchangeReady" : "outbounds.notChecked"
}

export function federationServiceResult(peer: FederationPeer, { role, direction, profiles }: RoleDirection) {
  const service = peer.services?.find((item) => item.role === role)
  const settings = peer.policy?.roles.find((item) => item.role === role)
  const receiving = direction !== "send" && (settings?.receiveEnabled ?? settings?.receiveCatalog ?? true)
  const sending = direction !== "receive" && (settings?.sendCatalog ?? true)
  if (!receiving && !sending) {
    return {
      lastSuccessAt: null, error: null, summary: "federation.syncOff" as const,
      catalog: undefined, subscriptions: null, profiles: null,
    }
  }
  const catalog = receiving ? peer.exchange?.catalogs.find((item) => item.role === role) : undefined
  const copies = receiving && (role === "amnezia" || role === "subscriptions") && (profiles ?? role === "subscriptions")
  const failure = service?.error ?? (catalog?.available === false ? "service-unavailable" : null)
  const error: TextKey | null = failure === "unreachable" ? "federation.serviceUnreachable"
    : failure ? exchangeErrors.get(failure) ?? "federation.exchangeUnavailable" : null
  const lastSuccessAt = service?.lastSuccessAt
  const summary: TextKey = receiving
    ? catalog?.available || lastSuccessAt ? "federation.catalogReceived" : "federation.waiting"
    : lastSuccessAt ? "federation.catalogSent" : "federation.waitingRequest"

  return {
    lastSuccessAt, error, summary, catalog,
    subscriptions: copies && role === "subscriptions" ? service?.subscriptions : null,
    profiles: copies ? service?.profiles : null,
  }
}

const linkLabels: Record<FederationLink["status"], TextKey> = {
  pending: "outbounds.notChecked",
  online: "federation.online",
  stale: "federation.stale",
  offline: "federation.exchangeUnreachable",
  disabled: "federation.disabled",
  "remote-disabled": "federation.remoteDisabled",
  revoked: "federation.revoked",
  unsupported: "federation.unsupported",
}

export function federationLinkState({ link, exchange }: Pick<ServerSummary, "link" | "exchange">) {
  const revoked = link?.status === "revoked"
  const status = !revoked && link?.enabled === false ? "disabled" : link?.status
  const allowed = status !== "disabled" && status !== "remote-disabled" && !revoked
  return {
    text: status ? linkLabels[status] : federationExchangeStatus(exchange),
    color: status === "online" ? "text-good" : status === "offline" || revoked ? "text-alarm" : "text-muted",
    canEnable: !!link && !revoked,
    canCheck: !!link && status !== "disabled" && !revoked,
    allowed,
  }
}

export const federationStatuses = new Set<TextKey>([
  ...Object.values(linkLabels), ...exchangeErrors.values(), "federation.exchangeReady", "federation.exchangeLegacy",
])

export function filterPeers(peers: ServerSummary[], { find = "", service, direction, status }: {
  find?: string
  service?: string
  direction?: string
  status?: string
}) {
  const search = find.trim().toLowerCase()
  return peers.flatMap((peer) => {
    if (!peer.address.toLowerCase().includes(search) || (status && federationLinkState(peer).text !== status)) {
      return []
    }
    if (!service && !direction) { return [peer] }
    const roles = peer.roles.filter((item) =>
      (!service || item.role === service) && (!direction || item.direction === direction))
    return roles.length ? [{ ...peer, roles }] : []
  })
}

export function federationPeerPath(serverId: string) {
  return `/routing/channels/peers/${encodeURIComponent(serverId)}`
}
