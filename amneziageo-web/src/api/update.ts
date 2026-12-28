import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

export type UpdateChannel = "stable" | "beta" | "test"

export interface UpdateLatest {
  version: string
  published: string | null
  notes: string
}

export interface UpdateRun {
  from: string
  to: string
  state: "running" | "done" | "failed"
  started: string
  log: string[]
  seen: boolean
  rollback?: boolean
}

export interface UpdateState {
  current: string
  channel: UpdateChannel
  testAvailable: boolean
  mode: string
  blocker: string
  checked: string | null
  latest: UpdateLatest | null
  stage: "idle" | "checking" | "downloading" | "starting"
  fault: { error: string; message: string } | null
  run: UpdateRun | null
}

export interface UpdateBackup {
  id: string
  createdAt?: string
  installedAt: string | null
  from: string | null
  to: string | null
  bytes: number
  canRollback: boolean
}

interface UpdateBackups {
  items: UpdateBackup[]
  busy: boolean
}

const backupsKey = ["update-backups"]

export function busy(state: UpdateState | undefined): boolean {
  return (
    state !== undefined &&
    (state.stage === "downloading" || state.stage === "starting" || state.run?.state === "running")
  )
}

export function useUpdate(enabled = true, watching = false) {
  return useQuery({
    queryKey: ["update"],
    enabled,
    queryFn: async () => (await client.get<UpdateState>("/update", { timeout: 5000 })).data,
    refetchInterval: (query) => (watching || busy(query.state.data) ? 3000 : 60000),
  })
}

export function useCheckUpdate() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async () => (await client.post<UpdateState>("/update/check", null, { timeout: 90000 })).data,
    onSuccess: (state) => {
      queryClient.setQueryData(["update"], state)
    },
  })
}

export function useSeeUpdate() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async () => (await client.post<UpdateState>("/update/seen")).data,
    onSuccess: (state) => {
      queryClient.setQueryData(["update"], state)
    },
  })
}

export function useApplyUpdate() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async (version: string) => (await client.post<UpdateState>("/update/apply", { version })).data,
    onSuccess: (state) => {
      queryClient.setQueryData(["update"], state)
      void queryClient.invalidateQueries({ queryKey: backupsKey })
    },
  })
}

export function useUpdateBackups() {
  return useQuery({
    queryKey: backupsKey,
    queryFn: async () => (await client.get<UpdateBackups>("/update/backups")).data,
    refetchInterval: (query) => query.state.data?.busy ? 3000 : 60000,
  })
}

export function useRollbackUpdateBackup() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async (id: string) => (
      await client.post<UpdateState>(`/update/backups/${encodeURIComponent(id)}/rollback`)
    ).data,
    onSuccess: (state) => {
      queryClient.setQueryData(["update"], state)
      void queryClient.invalidateQueries({ queryKey: backupsKey })
    },
  })
}

export function useDeleteUpdateBackup() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: async (id: string) => {
      await client.delete(`/update/backups/${encodeURIComponent(id)}`)
    },
    onSuccess: (_, id) => {
      queryClient.setQueryData<UpdateBackups>(backupsKey, (list) => (
        list === undefined ? list : { ...list, items: list.items.filter((item) => item.id !== id) }
      ))
    },
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: backupsKey })
    },
  })
}

export function useSelectUpdateChannel() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (channel: UpdateChannel) => (await client.put<UpdateState>("/update/channel", { channel })).data,
    onSuccess: (state) => {
      queryClient.setQueryData(["update"], state)
    },
  })
}
