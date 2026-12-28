import { recheckDns } from "./dns"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

export type PortState = "open" | "closed" | "unknown"

export interface FirewallPort {
  port: number
  protocol: string
  state: PortState
  engine: string
}

// Whether the panel may hold ports open in the firewall of the host, and what keeps it from doing so.
export interface FirewallReach {
  engine: string
  able: boolean
  reason: "" | "no-rights" | "host-ufw"
  message: string
}

// What a save asks of the firewall: to hold the ports open, and to leave the ports that moved open.
export interface Holding {
  opened?: boolean
  keep?: boolean
}

// What holds a port open: an endpoint, the panel or the subscriptions.
export type PortOwner = { kind: "endpoint"; id: number } | { kind: "panel" } | { kind: "subscriptions" }

export interface TunnelFirewallCheck {
  kind: "dns" | "forward"
  interface: string
  source: string
  destination: string
  port: number
  protocol: string
  state: PortState | "no-user-allow"
}

export function useTunnelFirewall(id?: number) {
  return useQuery({
    queryKey: ["firewall", "tunnel", id],
    queryFn: async ({ signal }) => (await client.get<{ resolverRunning: boolean; checks: TunnelFirewallCheck[] }>("/firewall/tunnel/" + id, { signal })).data,
    enabled: id !== undefined,
    staleTime: 10000,
  })
}

export function useAllowTunnel() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: async ({ id, checks }: { id: number; checks: TunnelFirewallCheck[] }) => {
      await client.post("/firewall/tunnel/" + id + "/allow", checks)
    },
    onSettled: async (_data, _error, { id }) => {
      recheckDns(cache)
      await cache.invalidateQueries({ queryKey: ["firewall", "tunnel", id] })
    },
  })
}

export function usePortState(port: number, enabled: boolean, protocol: "tcp" | "udp" = "tcp") {
  return useQuery({
    queryKey: ["firewall", "port", protocol, port],
    queryFn: async ({ signal }) => (await client.get<FirewallPort>("/firewall/port", { params: { port, protocol }, signal })).data,
    enabled: enabled && Number.isInteger(port) && port > 0 && port <= 65535,
    staleTime: 10000,
  })
}

// Asks once a while whether the panel may change the firewall of the host.
export function useFirewall(enabled = true) {
  return useQuery({
    queryKey: ["firewall", "reach"],
    queryFn: async () => (await client.get<FirewallReach>("/firewall")).data,
    enabled,
    staleTime: 300000,
    retry: false,
  })
}

// Holds the ports of an endpoint, the panel or the subscriptions open at once.
export function useOpenPort() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async (owner: PortOwner) => {
      await client.post(pathOf(owner))
    },
    onSuccess: () => recheckDns(queryClient),
    onSettled: async (_answer, _error, owner) => {
      await queryClient.invalidateQueries({ queryKey: ["firewall"] })
      await queryClient.invalidateQueries({ queryKey: [keyOf(owner)] })
    },
  })
}

export function outside(listen: string[]) {
  return listen.length === 0 || listen.some((address) => !loopback(address))
}

function loopback(address: string) {
  return address === "::1" || address === "localhost" || address.startsWith("127.")
}

function pathOf(owner: PortOwner): string {
  if (owner.kind === "endpoint") {
    return `/configs/${owner.id}/open`
  }

  return owner.kind === "panel" ? "/panel/open" : "/subscription/open"
}

function keyOf(owner: PortOwner): string {
  if (owner.kind === "endpoint") {
    return "configs"
  }

  return owner.kind === "panel" ? "panel" : "subscription"
}
