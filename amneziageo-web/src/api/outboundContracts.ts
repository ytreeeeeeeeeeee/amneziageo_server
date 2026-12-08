import type { RouteLink } from "./routingEntries"

export interface OutboundService { port: number; serverName: string; pin: string }

export interface DiscoveredProxy {
  id: string
  name: string
  transport: string
  host: string
  port: number
  path: string
  compatible: boolean
  reached: boolean | null
}

export interface OutboundDiscovery {
  active: string | null
  legacyActive?: string | null
  checkedUtc: string | null
  fault: string
  offers: DiscoveredProxy[]
}

export interface OutboundProbe {
  isReached: boolean
  falls: number
  at: string
  health?: "unknown" | "healthy" | "degraded" | "unavailable"
  attempts?: number
  missed?: number
  lastSuccess?: string | null
}


export interface OutboundState {
  hasLink: boolean
  rxBytes: number | null
  txBytes: number | null
  isAlive: boolean
  fault: string
  carries: boolean
  probe: OutboundProbe | null
}

export interface OutboundDraftBase {
  name: string
  kind: string
  isEnabled: boolean
  dns: string[]
  probe: string
  probeEvery: number
  closePrivate: boolean
  balancers?: number[]
  rules?: number[]
  ruleLinks?: RouteLink[]
}

export interface OutboundBase extends OutboundDraftBase {
  id: number
  parentId?: number | null
  service?: OutboundService
  discovery?: OutboundDiscovery
  hasProxyToken?: boolean
  position: number
  mark: number
  table: number
  state: OutboundState | null
  createdUtc: string
  updatedUtc: string
}

export function commonDraftOf(outbound: OutboundBase): Omit<OutboundDraftBase, "kind"> {
  return {
    name: outbound.name,
    isEnabled: outbound.isEnabled,
    dns: outbound.dns,
    probe: outbound.probe,
    probeEvery: outbound.probeEvery,
    closePrivate: outbound.closePrivate,
  }
}
