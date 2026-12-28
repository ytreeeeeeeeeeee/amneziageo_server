import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"
import type { TunnelAddressConflict } from "./tunnelAddressConflict"

export interface Versions {
  runtime: string
  distribution: string
  kernel: string
  wstunnel: string
  addressConflicts?: TunnelAddressConflict[]
}

export interface JournalEntry {
  time: string
  level: string
  category: string
  message: string
  fault: string
}

export function useVersions(enabled = true) {
  return useQuery({
    enabled,
    queryKey: ["diagnostics"],
    queryFn: async () => (await client.get<Versions>("/diagnostics")).data,
  })
}

interface JournalSettings {
  minimumLevel: string
}

const settingsKey = ["diagnostics", "minimumLevel"]

export function useJournalSettings() {
  return useQuery({
    queryKey: settingsKey,
    queryFn: async () => (await client.get<JournalSettings>("/diagnostics/log/level")).data,
  })
}

export function useSaveJournalSettings() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: async (minimumLevel: string) =>
      (await client.put<JournalSettings>("/diagnostics/log/level", { minimumLevel })).data,
    onSuccess: async (saved) => {
      await cache.cancelQueries({ queryKey: settingsKey })
      cache.setQueryData(settingsKey, saved)
    },
  })
}

export function useJournal(reference: string | null, level: string) {
  return useQuery({
    queryKey: ["diagnostics", "log", reference, level],
    queryFn: async () => (await client.get<JournalEntry[]>("/diagnostics/log", {
      params: level ? { reference, level, orHigher: true } : { reference },
    })).data,
  })
}
