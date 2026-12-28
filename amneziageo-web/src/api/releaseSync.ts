import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { releaseRoad } from "./clientUpdates"

export interface ReleaseSource {
  kind?: "github" | "server"
  url: string
  stable: boolean
  beta: boolean
  enabled?: boolean
  isDefault?: boolean
  automatic?: boolean | null
  hasToken?: boolean
  token?: string
}

export interface SyncResult {
  downloaded: number
  skipped: number
  conflicts: number
  failed: number
  conflictIds: string[]
  failedIds: string[]
}

export interface ReleasePreset {
  source: ReleaseSource
  automatic: boolean
}

export interface SyncItem {
  id: string
  kind: "github" | "server" | "linked"
  url: string
  receive: boolean
  send: boolean
  enabled: boolean
  automatic: boolean
  running: boolean
  canCancel: boolean
  cancelled: boolean
  lastAttempt: string | null
  lastSuccess: string | null
  last: SyncResult | null
  error: string | null
  stage?: "catalog" | "download"
  channel?: string | null
}

export interface SyncStatus {
  items: SyncItem[]
  automatic: boolean
  linkedOnly: boolean
  sources: string[]
  github: ReleaseSource[]
  available: boolean
  preset?: ReleasePreset
  running: boolean
  hasDownloadToken?: boolean
  canCancel?: boolean
  cancelled?: boolean
  last: SyncResult | null
}

export type SyncAction =
  | { run: string }
  | { linked: { id: string; enabled?: boolean; automatic?: boolean; remove?: boolean } }
  | { preset: ReleasePreset }
  | { automatic: boolean; linkedOnly?: boolean; downloadToken?: string; github?: ReleaseSource[]; target?: string }

export type Sync = ReturnType<typeof useReleaseSync>


const queryKey = ["client-updates", "sync"]

export function useReleaseSync() {
  const cache = useQueryClient()
  const { http, base } = releaseRoad()
  const path = `${base}/sync`
  const reload = () => Promise.all([
    cache.invalidateQueries({ queryKey: ["client-releases"] }),
    cache.invalidateQueries({ queryKey: base ? ["client-updates"] : ["updates-status"], exact: true }),
  ])
  const status = useQuery({
    queryKey,
    queryFn: async ({ signal }) => {
      const current = (await http.get<SyncStatus>(path, { signal })).data
      if (!current.running && cache.getQueryData<SyncStatus>(queryKey)?.running) {
        void reload()
      }
      return current
    },
    refetchInterval: (query) => query.state.data?.running ? 2500 : false,
    refetchOnMount: "always",
    refetchOnWindowFocus: true,
  })
  function show(current: SyncStatus) {
    void cache.cancelQueries({ queryKey })
    cache.setQueryData(queryKey, current)
  }
  const change = useMutation({
    mutationKey: ["settings", "updates"],
    gcTime: 0,
    mutationFn: async (action: SyncAction) => {
      if ("run" in action) {
        return (await http.post<SyncStatus>(`${path}/${encodeURIComponent(action.run)}/run`, {}, { timeout: 0 })).data
      }
      if ("linked" in action) {
        return (await http.put<SyncStatus>(`${path}/linked`, action.linked)).data
      }
      if ("preset" in action) {
        return (await http.post<SyncStatus>(`${path}/defaults`, action.preset)).data
      }
      return (await http.put<SyncStatus>(path, { ...action, target: undefined })).data
    },
    onMutate: () => cache.cancelQueries({ queryKey }),
    onSuccess: (current, action) => {
      show(current)
      if ("linked" in action) {
        void cache.invalidateQueries({ queryKey: ["federation"] })
      } else if ("preset" in action) {
        void reload()
        if (base) {
          void cache.invalidateQueries({ queryKey: ["services"] })
        }
      } else if ("run" in action ? !current.running : action.downloadToken !== undefined) {
        void reload()
      }
    },
    onError: () => { void cache.invalidateQueries({ queryKey }) },
  })
  const cancel = useMutation({
    mutationFn: async (id: string) => (await http.post<SyncStatus>(`${path}/${encodeURIComponent(id)}/cancel`, {}, { timeout: 0 })).data,
    onSuccess: (current) => {
      show(current)
      void reload()
    },
    onError: () => { void cache.invalidateQueries({ queryKey }) },
  })
  return { status, change, cancel }
}
