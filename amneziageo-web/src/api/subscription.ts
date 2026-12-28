import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"
import type { Holding } from "./firewall"

export interface SubscriptionDraft {
  isEnabled: boolean
  separate: boolean
  listen: string[]
  domains: string[]
  port: number
  path: string
  certificate: string
  certificateKey: string
  updateHours: number
  linkedRefreshMinutes: number
  title: string
}

export interface Subscription extends SubscriptionDraft {
  opened: boolean
  certificates: string[]
  addresses: string[]
  certificateRoot: string
  fault: string
}

export function useSubscription(enabled = true) {
  return useQuery({
    queryKey: ["subscription"],
    queryFn: async () => (await client.get<Subscription>("/subscription")).data,
    enabled,
  })
}

export function useSaveSubscription() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationKey: ["settings", "subscriptions"],
    mutationFn: (draft: SubscriptionDraft & Holding) => client.put("/subscription", draft),
    onSuccess: async () => {
      void queryClient.invalidateQueries({ queryKey: ["firewall", "port"] })
      await queryClient.invalidateQueries({ queryKey: ["subscription"] })
      await queryClient.invalidateQueries({ queryKey: ["client-config"] })
      await queryClient.invalidateQueries({ queryKey: ["components"] })
    },
  })
}

export function draftOf(one: Subscription): SubscriptionDraft {
  return {
    isEnabled: one.isEnabled,
    separate: one.separate,
    listen: one.listen,
    domains: one.domains,
    port: one.port,
    path: one.path,
    certificate: one.certificate,
    certificateKey: one.certificateKey,
    updateHours: one.updateHours,
    linkedRefreshMinutes: one.linkedRefreshMinutes ?? 15,
    title: one.title,
  }
}
