import { useProxies } from "@/api/proxies"
import type { FederationRole } from "@/api/federation"
import type { ComponentState, InstalledComponent } from "@/api/components"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"

const words: Record<ComponentState, TextKey> = {
  running: "components.running",
  stopped: "components.stopped",
  "not installed": "components.notInstalled",
  unknown: "components.unknown",
}

export function ComponentStatus({ role, component, state = component.state }: {
  role: FederationRole
  component: InstalledComponent
  state?: ComponentState
}) {
  const t = useText()
  const checkEmpty = role === "proxy" && component.installed && component.kind === "local" && state === "stopped"
  const proxies = useProxies(checkEmpty)
  const label = checkEmpty && proxies.isSuccess && proxies.data.length === 0
    ? "components.notConfigured"
    : words[state]

  return <span className={state === "running" ? "text-good" : "text-muted"}>{t(label)}</span>
}
