import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

export type GeoKind = "geoip" | "geosite"

export interface GeoSource {
  id: number
  name: string
  kind: GeoKind
  url: string
  position: number
  isEnabled: boolean
  updatedUtc: string | null
  sha256: string
  entryCount: number
  size: number
  lastError: string
}

export interface GeoSourceDraft {
  name: string
  kind: GeoKind
  url: string
  isEnabled: boolean
}

export interface GeoKeys {
  countries: string[]
  categories: string[]
}

export function useGeoSources() {
  return useQuery({
    queryKey: ["geo", "sources"],
    queryFn: async () => (await client.get<GeoSource[]>("/geo/sources")).data,
  })
}

export function useGeoKeys() {
  return useQuery({
    queryKey: ["geo", "keys"],
    queryFn: async () => (await client.get<GeoKeys>("/geo/keys")).data,
  })
}

export interface GeoEntries {
  total: number
  entries: string[]
}

export function useGeoEntries(key: string | null) {
  return useQuery({
    queryKey: ["geo", "entries", key],
    queryFn: async () => (await client.get<GeoEntries>("/geo/entries", { params: { key } })).data,
    enabled: key !== null,
    staleTime: 60000,
  })
}

export function useAddGeoSource() {
  return useRefreshing((draft: GeoSourceDraft) => client.post<GeoSource>("/geo/sources", draft))
}

export function useChangeGeoSource() {
  return useRefreshing(({ id, draft }: { id: number; draft: GeoSourceDraft }) =>
    client.put(`/geo/sources/${id}`, draft),
  )
}

export function useRemoveGeoSource() {
  return useRefreshing((id: number) => client.delete(`/geo/sources/${id}`))
}

export function useMoveGeoSource() {
  return useRefreshing(({ id, up, targetId }: { id: number; up: boolean; targetId?: number }) => client.post(`/geo/sources/${id}/move`, { up, targetId }))
}

export function useUpdateGeoSource() {
  return useRefreshing((id: number) => client.post(`/geo/sources/${id}/update`))
}

export function useUpdateGeo() {
  return useRefreshing(() => client.post("/geo/update"))
}

export function useRestoreGeoDefaults() {
  return useRefreshing(() => client.post("/geo/restore-defaults"))
}

export function draftOf(source: GeoSource): GeoSourceDraft {
  return {
    name: source.name,
    kind: source.kind,
    url: source.url,
    isEnabled: source.isEnabled,
  }
}

function useRefreshing<TArgs, TResult>(call: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: call,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["geo"] })
    },
  })
}
