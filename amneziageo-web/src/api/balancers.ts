import { recheckDns } from "./dns"
import type { RouteLink } from "./routingEntries"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

export type BalanceStrategy = "priority" | "random" | "best"

export interface BalancerMember {
  name: string
  isKnown: boolean
  isEnabled: boolean
  isAlive: boolean
  mark: number
}

export interface BalancerState {
  isLive: boolean
  preferred?: string | null
  members: BalancerMember[]
}

export interface Balancer {
  id: number
  name: string
  position: number
  isEnabled: boolean
  strategy: BalanceStrategy
  members: string[]
  proxyChoices?: Record<string, string>
  dns: string[]
  state: BalancerState
  createdUtc: string
  updatedUtc: string
}

export interface BalancerDraft {
  name: string
  isEnabled: boolean
  strategy: BalanceStrategy
  members: string[]
  proxyChoices?: Record<string, string>
  dns: string[]
  ruleLinks?: RouteLink[]
}

export function useBalancers() {
  return useQuery({
    queryKey: ["balancers"],
    queryFn: async () => (await client.get<Balancer[]>("/balancers")).data,
    refetchInterval: 15000,
  })
}

export function useAddBalancer() {
  return useRefreshing((draft: BalancerDraft) => client.post<Balancer>("/balancers", draft))
}

export function useChangeBalancer() {
  return useRefreshing(({ id, draft }: { id: number; draft: BalancerDraft }) =>
    client.put(`/balancers/${id}`, draft),
  )
}

export function useRemoveBalancer() {
  return useRefreshing(({ id, ruleLinks }: { id: number; ruleLinks: RouteLink[] }) =>
    ruleLinks.length === 0 ? client.delete(`/balancers/${id}`) : client.post(`/balancers/${id}/remove`, { ruleLinks }),
  )
}

export function useMoveBalancer() {
  return useRefreshing(({ id, up, targetId }: { id: number; up: boolean; targetId?: number }) => client.post(`/balancers/${id}/move`, { up, targetId }))
}

export function useSwitchBalancer() {
  return useRefreshing(({ id, on }: { id: number; on: boolean }) =>
    client.post(`/balancers/${id}/switch`, { on }),
  )
}

export function draftOf(balancer: Balancer): BalancerDraft {
  return {
    name: balancer.name,
    isEnabled: balancer.isEnabled,
    strategy: balancer.strategy,
    members: balancer.members,
    proxyChoices: balancer.proxyChoices ?? {},
    dns: balancer.dns ?? [],
  }
}

export const freshBalancer: BalancerDraft = {
  name: "",
  isEnabled: true,
  strategy: "priority",
  members: [],
  proxyChoices: {},
  dns: [],
}

function useRefreshing<TArgs, TResult>(call: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSuccess: async () => {
      recheckDns(queryClient)
      await queryClient.invalidateQueries({ queryKey: ["balancers"] })
      await queryClient.invalidateQueries({ queryKey: ["outbounds"] })
      await queryClient.invalidateQueries({ queryKey: ["routing-entries"] })
    },
  })
}
