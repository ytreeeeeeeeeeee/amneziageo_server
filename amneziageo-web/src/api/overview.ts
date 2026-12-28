import { useEffect } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import type { TunnelFirewallCheck } from "./firewall"
import { client } from "./client"
import { recheckDns, type DnsRouteFailure } from "./dns"

export interface Portion {
  used: number
  total: number
}

export interface Processor {
  model: string
  cores: number
  threads: number
  megahertz: number
}

export interface Traffic {
  sent: number
  received: number
  upload: number
  download: number
}

export interface Sockets {
  tcp: number
  udp: number
}

export interface Tunnel {
  loaded: boolean
  version: string
  interfaces: number
}

export interface StatusWindow {
  step: number
  cpu: number[]
  memory: number[]
  swap: number[]
  storage: number[]
  upload: number[]
  download: number[]
  sockets: number[]
}

export interface Overview {
  processor: Processor
  cpu: number
  memory: Portion
  swap: Portion
  storage: Portion
  traffic: Traffic
  sockets: Sockets
  tunnel: Tunnel
  hostUptime: number
  panelUptime: number
  panelMemory: number
  panelThreads: number
  addresses: string[]
  window: StatusWindow
}

export interface ServicePort {
  protocol: string
  port: number
}

export interface ServiceFault {
  firewall?: TunnelFirewallCheck
  code: string
  detail: string
}

export interface ServiceHealth {
  kind: string
  proxyId?: number | null
  name: string
  ports: ServicePort[]
  shared: boolean
  parts: string[]
  faults: ServiceFault[]
  notes: ServiceFault[]
  until: string | null
  since: string
}

export interface ServicesReport {
  checking?: string[]
  dnsFailures?: DnsRouteFailure[]
  checked: string | null
  services: ServiceHealth[]
  panelPort: number
}

export function useServices(on: boolean) {
  return useQuery({
    queryKey: ["services"],
    queryFn: async ({ signal }) => (await client.get<ServicesReport>("/overview/services", { signal })).data,
    staleTime: Infinity,
    enabled: on,
  })
}

export function rechecking(report: ServicesReport | undefined, kind: string) {
  return report?.checking?.some((key) => key === "manual" || key === "all" || key === kind) ?? false
}

export function useCheckServices() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: () => client.post("/overview/services", null, { timeout: 120000 }),
    onSettled: () => {
      recheckDns(cache)
      void cache.invalidateQueries({ queryKey: ["firewall"] })
      return Promise.all([
        cache.invalidateQueries({ queryKey: ["services"] }),
        cache.invalidateQueries({ queryKey: ["components"] }),
      ])
    },
  })
}

// The stream only signals changes. The report still requires a current session.
export function useServiceEvents(enabled: boolean) {
  const cache = useQueryClient()
  useEffect(() => {
    if (!enabled) {
      return
    }

    const controller = new AbortController()
    const { signal } = controller
    let timer: number | undefined
    let delay = 1000
    let revision = ""

    async function refresh() {
      const key = ["services"]
      const previous = cache.getQueryData<ServicesReport>(key)
      await cache.cancelQueries({ queryKey: key })
      if (signal.aborted) {
        return
      }

      await cache.invalidateQueries({ queryKey: key })
      const report = cache.getQueryData<ServicesReport>(key)
      if (report?.checked && !report.checking?.length && (previous?.checking?.length || report.checked !== previous?.checked)) {
        void cache.invalidateQueries({ queryKey: ["components"] })
      }
    }

    async function listen() {
      try {
        const response = await client.get<ReadableStream<Uint8Array>>("/overview/services/events", {
          adapter: "fetch", responseType: "stream", timeout: 0, signal,
        })
        if (!String(response.headers["content-type"]).startsWith("text/event-stream")) {
          return
        }

        const reader = response.data.getReader()
        const decoder = new TextDecoder()
        let buffer = ""
        while (!signal.aborted) {
          const { done, value } = await reader.read()
          if (done || signal.aborted) {
            break
          }

          delay = 1000
          buffer += decoder.decode(value, { stream: true })
          const lines = buffer.split("\n")
          buffer = lines.pop() ?? ""
          const latest = lines.filter((line) => line.startsWith("data:")).at(-1)?.slice(5).trim()
          if (!latest || latest === revision) {
            continue
          }

          revision = latest
          void refresh()
        }
      } catch {
        if (signal.aborted) {
          return
        }
        delay = Math.min(delay * 2, 60000)
      }

      if (!signal.aborted) {
        timer = window.setTimeout(listen, delay)
      }
    }

    void listen()
    return () => {
      controller.abort()
      window.clearTimeout(timer)
    }
  }, [cache, enabled])
}

export function useOverview(enabled = true, refetchInterval: number | false = 2000) {
  return useQuery({
    enabled,
    queryKey: ["overview"],
    queryFn: async () => (await client.get<Overview>("/overview")).data,
    refetchInterval,
  })
}
