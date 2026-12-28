import type { Inbound } from "./clients"
import type { Text } from "@/i18n"

export interface InboundAccess {
  inherit: boolean
  all: boolean
  interface: boolean
  server: boolean
  clients: number[]
}

export function legacyAccess(inbound: Inbound): InboundAccess {
  return { inherit: inbound === "endpoint", all: inbound === "network", interface: false, server: inbound === "server", clients: [] }
}

export function accessKeys(access: InboundAccess): string[] {
  if (access.inherit) return ["inherit"]
  if (access.all) return ["all"]
  return [...(access.interface ? ["interface"] : []), ...(access.server ? ["server"] : []), ...access.clients.map((id) => `client:${id}`)]
}

export function accessOf(keys: string[]): InboundAccess {
  const last = keys.at(-1)
  const all = last === "all"
  const inherit = last === "inherit"
  return {
    inherit, all,
    interface: !all && !inherit && keys.includes("interface"),
    server: !all && !inherit && keys.includes("server"),
    clients: all || inherit ? [] : keys.filter((key) => key.startsWith("client:")).map((key) => Number(key.slice(7))),
  }
}

export function accessText(t: Text, access: InboundAccess | null | undefined, inbound: Inbound): string {
  const policy = access ?? legacyAccess(inbound)
  if (policy.inherit) return t("clients.inboundEndpoint")
  if (policy.all) return t("inbound.all")
  return [policy.interface ? t("inbound.interface") : "", policy.server ? t("inbound.server") : "",
    policy.clients.length ? t("inbound.selected", { count: policy.clients.length }) : ""].filter(Boolean).join(" · ") || t("inbound.none")
}
