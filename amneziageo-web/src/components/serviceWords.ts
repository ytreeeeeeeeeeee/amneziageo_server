import type { FederationRole } from "@/api/federation"
import type { ServiceHealth } from "@/api/overview"
import type { Text, TextKey } from "@/i18n"

const serviceTitles: Record<string, TextKey> = {
  panel: "services.panel",
  subscription: "services.subscription",
  endpoint: "services.endpoint",
  dns: "services.dns",
  certificate: "services.certificate",
  updates: "services.updates",
  proxy: "services.proxy",
}

export function serviceTitle(one: ServiceHealth, t: Text): string {
  const name = Object.hasOwn(serviceTitles, one.kind) ? serviceTitles[one.kind] : undefined
  return name ? t(name, { name: one.name }) : t("services.title")
}

export function serviceInstalled(kind: string, installed: (role: FederationRole) => boolean): boolean {
  switch (kind) {
    case "endpoint":
    case "dns":
      return installed("amnezia")
    case "subscription":
      return installed("subscriptions")
    case "updates":
    case "proxy":
      return installed(kind)
    default:
      return true
  }
}
