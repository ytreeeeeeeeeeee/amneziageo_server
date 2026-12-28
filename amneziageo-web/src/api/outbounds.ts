import { recheckDns } from "./dns"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import axios from "axios"
import { client } from "./client"

import type { Outbound, OutboundDraft, OutboundKind } from "./outboundTypes"
export type { Outbound, OutboundDraft, OutboundKind } from "./outboundTypes"
export type { DiscoveredProxy, OutboundState } from "./outboundContracts"

export type TunnelSummary<T extends Outbound = Outbound> = T extends Outbound
  ? Pick<T, "id" | "name" | "kind" | "isEnabled" | "probe" | "state">
  : never

export function useTunnelSummaries() {
  return useQuery({
    queryKey: ["outbounds", "inventory"],
    queryFn: async ({ signal }) => (await client.get<TunnelSummary[]>("/components/tunnels", { signal })).data,
    refetchInterval: 15000,
  })
}

export function useOutbounds(enabled = true) {
  return useQuery({
    enabled,
    queryKey: ["outbounds"],
    queryFn: async () => (await client.get<Outbound[]>("/outbounds")).data,
    refetchInterval: 15000,
  })
}

interface OutboundProxyChoice {
  id: number
  name: string
  host: string
  port: number
  allowAnonymous: boolean
}

export function useOutboundProxies(host: string, port: number, enabled: boolean) {
  return useQuery({
    queryKey: ["proxies", "outbound", host, port],
    queryFn: async () => (await client.get<OutboundProxyChoice[]>("/outbounds/proxies", { params: { host, port } })).data,
    enabled: enabled && host.trim() !== "" && port >= 1 && port <= 65535,
  })
}

export function useFreshOutbound(enabled: boolean, name: string, kind: OutboundKind) {
  return useQuery({
    queryKey: ["outbounds", "draft", name, kind],
    queryFn: async () =>
      (await client.get<Outbound>(`/outbounds/draft?name=${encodeURIComponent(name)}&kind=${kind}`)).data,
    enabled,
    gcTime: 0,
    staleTime: 0,
  })
}

export function useAddOutbound() {
  return useRefreshing((draft: OutboundDraft) => client.post<Outbound>("/outbounds", draft))
}

export function useChangeOutbound() {
  return useRefreshing(({ id, draft }: { id: number; draft: OutboundDraft }) => client.put<Outbound>(`/outbounds/${id}`, draft))
}

export function useRemoveOutbound() {
  return useRefreshing((id: number) => client.delete(`/outbounds/${id}`))
}

export function useMoveOutbound() {
  return useRefreshing(({ id, up, targetId }: { id: number; up: boolean; targetId?: number }) => client.post(`/outbounds/${id}/move`, { up, targetId }))
}

export function useSwitchOutbound() {
  return useRefreshing(({ id, on }: { id: number; on: boolean }) => client.post(`/outbounds/${id}/switch`, { on }))
}

export function useApplyOutbound() {
  return useRefreshing((id: number) => client.post(`/outbounds/${id}/apply`))
}

export function useProbeOutbound() {
  return useRefreshing((id: number) => client.post(`/outbounds/${id}/probe`))
}

export { draftOf, reuseDraft } from "./outboundTypes"

export function outboundSaved(error: unknown): boolean {
  if (!axios.isAxiosError<{ error?: string; savedId?: number }>(error)) {
    return false
  }

  const reply = error.response
  return reply?.status === 409 && reply.data?.error === "host-refused" && typeof reply.data.savedId === "number"
}

function useRefreshing<TArgs, TResult>(call: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSettled: async (_data, error) => {
      if (error === null || (axios.isAxiosError(error) && error.response?.status === 409)) {
        recheckDns(queryClient)
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: ["outbounds"] }),
          queryClient.invalidateQueries({ queryKey: ["balancers"] }),
          queryClient.invalidateQueries({ queryKey: ["routing-entries"] }),
          queryClient.invalidateQueries({ queryKey: ["dns-conflicts"] }),
        ])
      }
    },
  })
}
