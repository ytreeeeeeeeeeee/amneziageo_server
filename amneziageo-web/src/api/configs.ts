import { recheckDns } from "./dns"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import axios from "axios"
import type { Text } from "@/i18n"
import { tunnelFault } from "./tunnelAddressConflict"
import type { Inbound } from "./clients"
import { client } from "./client"
import type { InboundAccess } from "./inboundAccess"
import type { Holding } from "./firewall"

export const cpsPresets = [
  { id: "quic", label: "QUIC" },
  { id: "stun", label: "STUN" },
  { id: "sip", label: "SIP/UDP" },
  { id: "dns", label: "DNS" },
] as const

type CpsPreset = typeof cpsPresets[number]["id"]

export interface Obfuscation {
  jc: number
  jmin: number
  jmax: number
  s1: number
  s2: number
  s3: number
  s4: number
  h1: string
  h2: string
  h3: string
  h4: string
  i1: string | null
  i2: string | null
  i3: string | null
  i4: string | null
  i5: string | null
  cpsProfile?: CpsPreset | "custom" | null
  headerProtectionKey: string
  contentPaddingAddition: string
  rekeyAfterTime: string
  rekeyTimeout: string
  rejectAfterTime: string
  keepaliveTimeout: string
  maxHandshakeAttempts: string
  randomTrailers: boolean
  disableCookies: boolean
}

export interface ConfigSubnetOverlap {
  name: string
  range: string
  otherName: string
  otherRange: string
}

export interface Config {
  id: number
  name: string
  host: string
  listenPort: number
  udpPrivate: boolean
  address: string[]
  ipv6AutoAddress?: string
  dns: string[]
  allowedIps: string[]
  mtu: number
  keepalive: number
  offlineAfter: number
  isEnabled: boolean
  isDefault: boolean
  subnetOverlap?: ConfigSubnetOverlap | null
  nat: boolean
  opened: boolean
  inbound: Inbound
  inboundAccess?: InboundAccess | null
  webSocket: boolean
  servicesPort: number
  webSocketPath: string
  blocked: string[]
  publicKey: string
  privateKey: string | null
  presharedKey: string | null
  hasPresharedKey?: boolean
  obfuscation: Obfuscation
  createdUtc: string
  updatedUtc: string
}

export interface ConfigDraft {
  name: string
  host: string
  listenPort: number
  udpPrivate: boolean
  address: string[]
  ipv6AutoAddress?: string
  dns: string[]
  allowedIps: string[]
  mtu: number
  keepalive: number
  offlineAfter: number
  isEnabled: boolean
  isDefault: boolean
  nat: boolean
  inbound: Inbound
  inboundAccess?: InboundAccess | null
  webSocket: boolean
  servicesPort: number
  webSocketPath: string
  blocked: string[]
  privateKey: string
  presharedKey: string
  obfuscation: Obfuscation
  defer?: boolean
  expectedRevision?: string
  expectedDraftRevision?: string
  expectedClientsRevision?: string
  rules?: number[]
}

export interface ConfigSync {
  name: string
  isDone: boolean
  message: string
}

export interface KeyPair {
  privateKey: string
  publicKey: string
}

export interface SingleKey {
  key: string
}

export function useConfigs(enabled = true) {
  return useQuery({
    enabled,
    queryKey: ["configs"],
    queryFn: async () => (await client.get<Config[]>("/configs")).data,
  })
}

export function useFreshConfig(enabled: boolean, name: string) {
  return useQuery({
    queryKey: ["configs", "draft", name],
    queryFn: async () => (await client.get<Config>(`/configs/draft?name=${encodeURIComponent(name)}`)).data,
    enabled,
    gcTime: 0,
    staleTime: 0,
  })
}

export interface ConfigIpv6Request {
  id?: number
  address: string[]
  ipv6AutoAddress: string
}

export interface ConfigIpv6 {
  available: boolean
  reason: string
  address: string[]
  ipv6AutoAddress: string
}

export function useConfigIpv6() {
  return useMutation({
    mutationFn: async (draft: ConfigIpv6Request) => (await client.post<ConfigIpv6>("/configs/ipv6", draft)).data,
  })
}

export function useAddConfig() {
  return useRefreshing(async (draft: ConfigDraft & Holding) => (await client.post<Config>("/configs", draft)).data)
}

export function useChangeConfig() {
  return useRefreshing(({ id, draft }: { id: number; draft: ConfigDraft & Holding }) =>
    client.put(`/configs/${id}`, draft),
  )
}

export function useSwitchConfig() {
  return useRefreshing(({ id, on }: { id: number; on: boolean }) => client.post(`/configs/${id}/switch`, { on }))
}

export function useRemoveConfig() {
  return useRefreshing((id: number) => client.delete(`/configs/${id}`))
}

export function usePresharedKey() {
  return useMutation({
    mutationFn: async () => (await client.post<SingleKey>("/configs/preshared")).data,
  })
}

export function useKeyPair() {
  return useMutation({
    mutationFn: async () => (await client.post<KeyPair>("/configs/keys")).data,
  })
}

export function useCpsProfile(group: "configs" | "outbounds") {
  return useMutation({
    mutationFn: async (preset: CpsPreset) => (await client.post<{ i1: string }>(`/${group}/cps/${preset}`)).data,
  })
}

export function useImportConfig() {
  return useMutation({
    mutationFn: async ({ name, text }: { name: string; text: string }) =>
      (await client.post<Config>("/configs/import", { name, text })).data,
  })
}

export interface Downed {
  error: string
  id: number
}

const downs = ["port-busy", "no-module", "no-rights", "forwarding-off", "raise-failed", "websocket-down", "inbound-access-not-applied"]

export function downedOf(error: unknown): Downed | null {
  if (!axios.isAxiosError(error)) {
    return null
  }

  const said = error.response?.data as Partial<Downed> | undefined

  return said?.error && downs.includes(said.error) && typeof said.id === "number"
    ? { error: said.error, id: said.id }
    : null
}

export function subnetOverlapText(t: Text, overlap: ConfigSubnetOverlap): string {
  return t("configs.subnetOverlap", {
    name: overlap.name, range: overlap.range, other: overlap.otherName, otherRange: overlap.otherRange,
  })
}

export function failure(t: Text, error: unknown): string {
  if (axios.isAxiosError(error) && error.response?.data?.error === "ipv6-check-failed") return t("error.ipv6CheckFailed")
  if (axios.isAxiosError(error) && error.response?.data?.error === "ipv6-address-unavailable") return t("error.ipv6AddressUnavailable")
  if (axios.isAxiosError(error) && error.response?.data?.error === "ipv6-auto-address-taken") return t("error.ipv6AutoAddressTaken")
  if (axios.isAxiosError(error) && error.response?.data?.error === "config-subnet-overlap") {
    const overlap = error.response.data.conflict as ConfigSubnetOverlap | undefined
    if (overlap) return subnetOverlapText(t, overlap)
  }
  return tunnelFault(t, error)
}

export function draftOf(config: Config): ConfigDraft {
  return {
    name: config.name,
    host: config.host,
    listenPort: config.listenPort,
    udpPrivate: config.udpPrivate ?? false,
    address: config.address,
    ipv6AutoAddress: config.ipv6AutoAddress ?? "",
    dns: config.dns,
    allowedIps: config.allowedIps,
    mtu: config.mtu,
    keepalive: config.keepalive,
    offlineAfter: config.offlineAfter,
    isEnabled: config.isEnabled,
    isDefault: config.isDefault,
    nat: config.nat,
    inbound: config.inbound,
    inboundAccess: config.inboundAccess ?? null,
    webSocket: config.webSocket,
    servicesPort: config.servicesPort,
    webSocketPath: config.webSocketPath,
    blocked: config.blocked,
    privateKey: config.privateKey ?? "",
    presharedKey: config.presharedKey ?? "",
    obfuscation: config.obfuscation,
  }
}

function useRefreshing<TArgs, TResult>(call: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSuccess: () => {
      recheckDns(queryClient)
      void queryClient.invalidateQueries({ queryKey: ["firewall", "tunnel"] })
      void queryClient.invalidateQueries({ queryKey: ["firewall", "port"] })
    },
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: ["configs"] })
      await queryClient.invalidateQueries({ queryKey: ["clients"] })
      await queryClient.invalidateQueries({ queryKey: ["client-config"] })
      await queryClient.invalidateQueries({ queryKey: ["client-info"] })
      await queryClient.invalidateQueries({ queryKey: ["routing-entries"] })
    },
  })
}

export interface ConfigChangePreview {
  baseRevision: string
  clientsRevision: string
  addressFault?: { code: string; message: string } | null
  clients: { id: number; name: string; revision: string; fields: string[]; requiresCoordination: boolean }[]
}
export interface PendingConfigChange {
  configId: number
  name: string
  createdUtc: string
  stale: boolean
  draftRevision: string
  preview: ConfigChangePreview
}
export function useConfigPreview() {
  return useMutation({ mutationFn: async ({ id, draft }: { id: number; draft: ConfigDraft & Holding }) =>
    (await client.post<ConfigChangePreview>(`/configs/${id}/preview`, draft)).data })
}
export function usePendingConfig(id: number, enabled = true) {
  return useQuery({ queryKey: ["configs", id, "pending"], enabled, queryFn: async () => {
    const reply = await client.get<PendingConfigChange>(`/configs/${id}/pending`)
    return reply.status === 204 ? null : reply.data
  } })
}
export function useApplyPendingConfig() {
  return useRefreshing((id: number) => client.post(`/configs/${id}/pending/apply`))
}
export function useCancelPendingConfig() {
  return useRefreshing((id: number) => client.delete(`/configs/${id}/pending`))
}
