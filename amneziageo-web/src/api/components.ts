import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import type { FederationRole } from "./federation"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { scopes } from "./scopes"
import { client } from "./client"

export type ComponentRole = Exclude<FederationRole, "amnezia">
export type ComponentState = "running" | "stopped" | "not installed" | "unknown"
export type ComponentAction = "start" | "stop"

export interface InstalledComponent {
  installed: boolean
  kind: "package" | "docker" | "local" | "none"
  state: ComponentState
  autostart: boolean
}

export type ComponentCatalog = Record<FederationRole, InstalledComponent> & { embedded?: FederationRole[] }

const componentKey = ["components"]

export function useComponents(enabled = true) {
  return useQuery({
    queryKey: componentKey,
    queryFn: async ({ signal }) => (await client.get<ComponentCatalog>("/components", { signal })).data,
    refetchOnWindowFocus: true,
    enabled,
  })
}

export function useInstallation() {
  const user = useAppSelector((state) => state.auth.user)
  const read = holds(user, scopes.readState)
  const manage = holds(user, scopes.manageAccess)
  const catalog = useComponents(read)
  const local = useQuery({
    queryKey: [...componentKey, "installed"],
    queryFn: async ({ signal }) => (await client.get<FederationRole[]>("/components/installed", { signal })).data,
    enabled: !read && manage,
    refetchOnWindowFocus: true,
  })
  const source = read ? catalog : local
  const roles = read ? catalog.data?.embedded : manage ? local.data : undefined
  const embedded = (role: FederationRole) => roles?.includes(role) ?? (read && catalog.data?.[role]?.kind === "local")
  const installed = (role: FederationRole) => read ? catalog.data?.[role]?.installed === true : embedded(role)
  return {
    installed, embedded,
    pending: (read || manage) && source.isPending,
    error: source.error,
  }
}

export function useInstalled() {
  return useInstallation().installed
}

export function useEmbedded() {
  return useInstallation().embedded
}

export function useChangeComponent(role: ComponentRole) {
  const cache = useQueryClient()

  return useMutation({
    mutationKey: ["power", role],
    mutationFn: async (action: ComponentAction) =>
      (await client.post<InstalledComponent>(`/components/${role}/${action}`, null, { timeout: 130000 })).data,
    onMutate: () => cache.cancelQueries({ queryKey: componentKey }),
    onSuccess: (saved) => {
      cache.setQueryData<ComponentCatalog>(componentKey, (previous) =>
        previous === undefined ? previous : { ...previous, [role]: saved })
    },
    onSettled: async () => {
      const keys = role === "proxy" ? [componentKey, ["proxies"], ["services"], ["overview"]] : [componentKey]
      await Promise.all(keys.map(queryKey => cache.invalidateQueries({ queryKey })))
    },
  })
}

export function useSetEmbedded(role: "subscriptions" | "updates") {
  const cache = useQueryClient()
  const key = role === "updates" ? "client-updates" : "subscription"
  return useMutation({
    mutationKey: ["power", role],
    mutationFn: async (enabled: boolean) =>
      (await client.put(`/${key}/enabled/${enabled}`, null, { timeout: 130000 })).data,
    onMutate: () => cache.cancelQueries({ queryKey: [key], exact: true }),
    onSuccess: async (saved) => {
      await cache.cancelQueries({ queryKey: [key], exact: true })
      cache.setQueryData([key], saved)
      if (role === "updates") {
        await cache.invalidateQueries({ queryKey: ["client-releases"], refetchType: "none" })
      }
    },
    onError: () => cache.invalidateQueries({ queryKey: [key], exact: true }),
    onSettled: async () => {
      const keys = role === "updates" ? [["client-updates", "sync"]] : [["client-config"], ["firewall", "port"]]
      await Promise.all([componentKey, ["services"], ["overview"], ...keys]
        .map(queryKey => cache.invalidateQueries({ queryKey })))
    },
  })
}

export function useInstallComponent() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: async ({ role, installed }: { role: FederationRole; installed: boolean }) =>
      (await client.put<InstalledComponent>(`/components/${role}/installation`, { installed }, { timeout: 130000 })).data,
    onMutate: () => cache.cancelQueries({ queryKey: componentKey }),
    onSuccess: (saved, { role }) => {
      cache.setQueryData<ComponentCatalog>(componentKey, (previous) =>
        previous === undefined ? previous : {
          ...previous, [role]: saved,
          embedded: previous.embedded?.filter((item) => item !== role).concat(saved.installed ? [role] : []),
        })
    },
    onSettled: async () => {
      await Promise.all([componentKey, ["federation"], ["panel"], ["overview"], ["services"], ["awg"],
        ["subscription"], ["client-updates"], ["outbounds"], ["configs"], ["proxies"], ["clients"]]
        .map((queryKey) => cache.invalidateQueries({ queryKey })))
    },
  })
}
