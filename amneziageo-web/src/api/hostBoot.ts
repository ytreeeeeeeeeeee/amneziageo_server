import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

export interface BootPlan {
  target: string
  plan: string[]
}

export interface HostBoot extends BootPlan {
  state: "ready" | "unknown" | "updating" | "bootRisk" | "vpnRisk" | "unavailable" | "repairing"
  current: string
  next: string
  reasons: string[]
  canRepair: boolean
  step: string
  error: string
}

const key = ["host", "boot"]

async function read(signal: AbortSignal, refresh = false) {
  return (await client.get<HostBoot>("/host/boot", { signal, params: refresh ? { refresh } : undefined, timeout: 60000 })).data
}

export function useHostBoot() {
  const cache = useQueryClient()
  const check = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => read(signal),
    refetchInterval: ({ state }) => {
      const mode = state.data?.state
      return mode === "repairing" || mode === "updating" ? 2500 : 30000
    },
  })

  async function refresh() {
    await cache.fetchQuery({
      queryKey: key,
      queryFn: ({ signal }) => read(signal, true),
      staleTime: 0,
    }).catch(() => undefined)
  }

  return { check, refresh }
}

export function useBootRepair() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: async (plan: BootPlan) => (await client.post<HostBoot>("/host/boot/repair", plan, { timeout: 60000 })).data,
    onMutate: () => cache.cancelQueries({ queryKey: key }),
    onSuccess: async (state) => {
      await cache.cancelQueries({ queryKey: key })
      cache.setQueryData(key, state)
    },
    onError: () => cache.invalidateQueries({ queryKey: key }),
  })
}
