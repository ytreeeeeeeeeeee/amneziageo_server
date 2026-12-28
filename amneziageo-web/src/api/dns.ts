import { useEffect, useState } from "react"
import type { QueryClient } from "@tanstack/react-query"
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import type { ClientDraft } from "./clients"
import { client } from "./client"
import type { ConfigDraft } from "./configs"
import { scopes } from "./scopes"
import type { TemplateDraft } from "./templates"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

// Where the name servers of a file come from: the level above, the resolver of the panel while the routing needs it or
// always, the network of the device, the servers listed or the ones of the endpoint.
export type DnsMode = "auto" | "routing" | "panel" | "network" | "own" | "endpoint"

// Where the name servers of a file were picked.
export type DnsFrom = "client" | "template" | "server" | "standins"

export type DnsLevel = "error" | "warning" | "hint"

export type DnsKind = "dns" | "rule" | "basic" | "template" | "config" | "client"

export interface DnsSubject {
  kind: DnsKind
  id: number
  name: string
}

export interface DnsAffected {
  id: number
  name: string
  from: DnsFrom
  choice: DnsMode
  source: string
  servers: string[]
}

export interface DnsFinding {
  code: string
  level: DnsLevel
  subjects: DnsSubject[]
  clients: DnsAffected[]
}

export interface DnsNeeds {
  rules: DnsSubject[]
  templates: DnsSubject[]
  picked: DnsAffected[]
  holders: DnsAffected[]
}

export interface DnsReport {
  needs: DnsNeeds
  findings: DnsFinding[]
}

export interface DnsLine {
  servers: string[]
  from: DnsFrom
  choice: DnsMode
  isPanel: boolean
  endpoint: string
  lost: boolean
}

export interface DnsCheck {
  line: DnsLine | null
  endpoint: string
  findings: DnsFinding[]
  lines: DnsLine[]
}

export interface DnsCheckRequest {
  id?: number
  client?: ClientDraft
  template?: TemplateDraft
  config?: ConfigDraft
  dns?: DnsDraft
}

export interface DnsRouteFailure {
  key: string
  source: {
    kind: "outbound" | "balancer" | "entry" | "rule" | "system"
    id: number | null
    name: string
  }
  outbound: string | null
  servers: string[]
  code?: string
  detail: string
  severity: "warning" | "error"
  journalReference: string | null
}

export interface DnsState {
  dnsFailures?: DnsRouteFailure[]
  isRunning: boolean
  listening: string[]
  fault: string
  questions: number
  cached: number
  failed: number
  added: number
  waiting: number
  names: number
  startedUtc: string | null
  keptOut: string[]
  needed: boolean
  holders: number
  picked: number
}

export interface DnsDraft {
  isEnabled: boolean
  port: number
  listen: string[]
  nameMinutes: number
  cacheSize: number
  minTtl: number
  maxTtl: number
  filesMode: DnsMode
  filesDns: string[]
}

export interface Resolver extends DnsDraft {
  pending: boolean
  state: DnsState
}

export function useResolver(poll = true, enabled = true) {
  return useQuery({
    queryKey: ["dns"],
    queryFn: async ({ signal }) => (await client.get<Resolver>("/dns", { signal })).data,
    enabled,
    refetchInterval: poll ? 5000 : false,
  })
}

export function useSaveResolver() {
  return useRefreshing((draft: DnsDraft) => client.put("/dns", draft))
}

export function useRestartResolver() {
  return useRefreshing(() => client.post("/dns/restart"))
}

// Who needs the resolver and what the settings that decide the name servers of the clients contradict.
export function useDnsConflicts() {
  const user = useAppSelector((s) => s.auth.user)

  return useQuery({
    queryKey: ["dns-conflicts"],
    queryFn: async ({ signal }) => (await client.get<DnsReport>("/dns/conflicts", { signal })).data,
    enabled: holds(user, scopes.readState),
    retry: false,
  })
}

// What a draft would contradict and the name servers it gives a file, asked once the draft stops changing.
export function useDnsCheck(request: DnsCheckRequest | null) {
  const user = useAppSelector((s) => s.auth.user)
  const settled = useSettled(request)

  return useQuery({
    queryKey: ["dns-check", settled],
    queryFn: async ({ signal }) => (await client.post<DnsCheck>("/dns/check", settled, { signal })).data,
    enabled: settled !== null && holds(user, scopes.readState),
    placeholderData: keepPreviousData,
    staleTime: 5000,
    retry: false,
  })
}

export function recheckDns(cache: QueryClient) {
  void cache.invalidateQueries({ queryKey: ["dns-check"] })
  void cache.invalidateQueries({ queryKey: ["dns-conflicts"] })
  void cache.invalidateQueries({ queryKey: ["dns"] })
}

// The findings that name a setting.
export function findingsOf(report: DnsReport | undefined, kind: DnsKind, id: number): DnsFinding[] {
  return (report?.findings ?? []).filter((one) => one.subjects.some((subject) => subject.kind === kind && subject.id === id))
}

// The findings that touch a client.
export function findingsAbout(report: DnsReport | undefined, id: number): DnsFinding[] {
  return (report?.findings ?? []).filter((one) => one.clients.some((affected) => affected.id === id))
}

const settleMs = 400

function useSettled<T>(value: T): T {
  const [held, setHeld] = useState(value)
  const key = JSON.stringify(value)

  useEffect(() => {
    const timer = window.setTimeout(() => setHeld(JSON.parse(key) as T), settleMs)

    return () => window.clearTimeout(timer)
  }, [key])

  return held
}

export function draftOf(resolver: Resolver): DnsDraft {
  return {
    isEnabled: resolver.isEnabled,
    port: resolver.port,
    listen: resolver.listen,
    nameMinutes: resolver.nameMinutes,
    cacheSize: resolver.cacheSize,
    minTtl: resolver.minTtl,
    maxTtl: resolver.maxTtl,
    filesMode: resolver.filesMode,
    filesDns: resolver.filesDns,
  }
}

function useRefreshing<TArgs>(call: (args: TArgs) => Promise<unknown>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSuccess: async () => {
      recheckDns(queryClient)
      await queryClient.invalidateQueries({ queryKey: ["routing-entries"] })
    },
  })
}
