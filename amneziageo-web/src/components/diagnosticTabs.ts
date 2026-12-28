export type DiagnosticTab = "services" | "events" | "connections" | "boot"

export function diagnosticTabs(readState: boolean, manageAccess: boolean, vpn: boolean): DiagnosticTab[] {
  const tabs: DiagnosticTab[] = []
  if (readState) {
    tabs.push("services")
  }
  if (manageAccess) {
    tabs.push("events")
    if (vpn) {
      tabs.push("connections")
    }
    tabs.push("boot")
  }
  return tabs
}

export function diagnosticTab(params: URLSearchParams, allowed: DiagnosticTab[]) {
  const requested = params.get("tab") ?? params.get("log") ??
    (params.has("entry") || params.has("level") || params.has("sort") ? "events" : "services")
  return allowed.find((tab) => tab === requested) ?? allowed[0]
}

export function diagnosticLink(params: URLSearchParams, tab: DiagnosticTab) {
  const next = new URLSearchParams(params)
  next.delete("log")
  next.set("tab", tab)
  return `?${next.toString()}`
}
