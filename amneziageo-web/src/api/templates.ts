import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"
import type { DnsMode } from "./dns"
import type { TrafficLimits } from "./trafficLimits"

export type TemplateDnsMode = "routing" | "system" | "linked" | "google" | "cloudflare" | "custom"

export interface TemplateDnsChoice {
  mode: TemplateDnsMode
  outboundId?: number | null
  servers?: string[] | null
}

export interface TemplateRoutingDns {
  default: TemplateDnsChoice
  overrides: Record<string, TemplateDnsChoice>
}

const routingDns: TemplateRoutingDns = { default: { mode: "routing" }, overrides: {} }

export interface Template {
  id: number
  name: string
  entries: string[]
  allowedIps: string[]
  missed: string[]
  dnsMode: DnsMode
  dns: string[]
  mtu: number | null
  keepalive: number | null
  proxyIds: number[]
  proxyFailover: boolean
  presets: number[]
  presetsOnly: boolean
  standIns: boolean
  routingDns?: Partial<TemplateRoutingDns> | null
  limits: TrafficLimits | null
  clients: number
  clientIds: number[]
  refreshedUtc: string | null
  createdUtc: string
  updatedUtc: string
}

export interface TemplateDraft {
  name: string
  entries: string[]
  dnsMode: DnsMode
  dns: string[]
  mtu: number | null
  keepalive: number | null
  proxyIds: number[]
  proxyFailover: boolean
  presets: number[]
  presetsOnly: boolean
  standIns: boolean
  routingDns: TemplateRoutingDns
  limits: TrafficLimits | null
  clients: number[]
}

export interface TemplatePart {
  entry: string
  total: number
  allowedIps: string[]
}

export interface TemplatePreview {
  total: number
  allowedIps: string[]
  missed: string[]
  parts: TemplatePart[]
}

export interface TemplateDefaults {
  allowedIps: string[]
  dns: string[]
  mtu: number
  keepalive: number
  clientIds: number[]
}

const slow = { timeout: 120000 }

export function useTemplates() {
  return useQuery({
    queryKey: ["templates"],
    queryFn: async () => (await client.get<Template[]>("/templates")).data,
  })
}

export function useTemplateDefaults() {
  return useQuery({
    queryKey: ["template-defaults"],
    queryFn: async () => (await client.get<TemplateDefaults>("/templates/defaults")).data,
  })
}

export function useDefaultTemplate() {
  return useQuery({
    queryKey: ["templates", "default"],
    queryFn: async () => (await client.get<Template>("/templates/default")).data,
  })
}

export function useChangeDefaultTemplate() {
  return useRefreshing((draft: TemplateDraft) => client.put("/templates/default", draft, slow))
}

export function useResetDefaultTemplate() {
  return useRefreshing(() => client.post("/templates/default/reset"))
}

export function useRefreshDefaultTemplate() {
  return useRefreshing(() => client.post("/templates/default/refresh", null, slow))
}

export function useTemplatePreview(entries: string[], standIns: boolean, dns: TemplateRoutingDns) {
  return useQuery({
    queryKey: ["template-preview", entries, standIns, dns],
    queryFn: async ({ signal }) =>
      (await client.post<TemplatePreview>("/templates/preview", { entries, standIns, routingDns: dns }, { ...slow, signal })).data,
    enabled: entries.length > 0,
    staleTime: 60000,
  })
}

export function useAddTemplate() {
  return useRefreshing(async (draft: TemplateDraft) => (await client.post<Template>("/templates", draft, slow)).data)
}

export function useChangeTemplate() {
  return useRefreshing(({ id, draft }: { id: number; draft: TemplateDraft }) =>
    client.put(`/templates/${id}`, draft, slow),
  )
}

export function useRefreshTemplate() {
  return useRefreshing((id: number) => client.post(`/templates/${id}/refresh`, null, slow))
}

export function useRemoveTemplate() {
  return useRefreshing((id: number) => client.delete(`/templates/${id}`))
}

export function useFreeClients() {
  return useRefreshing((clients: number[]) => client.put("/templates/default/clients", { clients }))
}

export function draftOf(template: Template): TemplateDraft {
  return {
    name: template.name,
    entries: template.entries,
    dnsMode: template.dnsMode,
    dns: template.dns,
    mtu: template.mtu,
    keepalive: template.keepalive,
    proxyIds: template.proxyIds ?? [],
    proxyFailover: template.proxyFailover ?? false,
    presets: template.presets,
    presetsOnly: template.presetsOnly,
    standIns: template.standIns,
    routingDns: {
      default: template.routingDns?.default ?? routingDns.default,
      overrides: template.routingDns?.overrides ?? routingDns.overrides,
    },
    limits: template.limits ?? null,
    clients: template.clientIds,
  }
}

export const freshTemplate: TemplateDraft = {
  name: "",
  entries: [],
  dnsMode: "auto",
  dns: [],
  mtu: null,
  keepalive: null,
  proxyIds: [],
  proxyFailover: false,
  presets: [],
  presetsOnly: false,
  standIns: false,
  routingDns,
  limits: null,
  clients: [],
}

function useRefreshing<TArgs, TResult>(call: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["templates"] })
      await queryClient.invalidateQueries({ queryKey: ["template-defaults"] })
      await queryClient.invalidateQueries({ queryKey: ["clients"] })
      await queryClient.invalidateQueries({ queryKey: ["presets"] })
      await queryClient.invalidateQueries({ queryKey: ["client-config"] })
      await queryClient.invalidateQueries({ queryKey: ["dns-conflicts"] })
    },
  })
}
