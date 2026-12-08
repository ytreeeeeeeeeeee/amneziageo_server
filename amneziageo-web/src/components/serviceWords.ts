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
  const name = serviceTitles[one.kind]
  return name ? t(name, { name: one.name }) : one.kind
}
