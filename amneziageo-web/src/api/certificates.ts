import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"
import type { CertificateDetails } from "./panel"

const resource = "/panel/certificates"
const key = ["panel", "certificates"]

export interface CatalogCertificate {
  id: number
  name: string
  chainPath: string
}

export interface CertificateBinding {
  certificateId: number
  transport: "tcp" | "quic"
  address: string
  port: number
  serverName: string
}

interface CertificateCatalog {
  certificates: CatalogCertificate[]
  bindings: CertificateBinding[]
}

interface CatalogCertificateDetails {
  record: CatalogCertificate
  certificates: CertificateDetails[]
}

export type CatalogChange =
  | { kind: "files"; id?: number; name: string; chainPath: string; keyPath: string }
  | { kind: "issue"; name: string; identities: string[]; days: number }
  | { kind: "delete"; id: number }
  | { kind: "bind"; binding: CertificateBinding; expectedCertificateId?: number }
  | { kind: "unbind"; binding: CertificateBinding }

export function useCertificateCatalog() {
  return useQuery({
    queryKey: key,
    queryFn: async () => (await client.get<CertificateCatalog>(resource)).data,
  })
}

export function useCatalogCertificate(id: number) {
  return useQuery({
    queryKey: [...key, id],
    queryFn: async () => (await client.get<CatalogCertificateDetails>(`${resource}/${id}`)).data,
  })
}

export function useChangeCertificateCatalog() {
  const cache = useQueryClient()
  return useMutation({
    mutationFn: async (change: CatalogChange) => {
      switch (change.kind) {
        case "files": {
          const files = { name: change.name, chainPath: change.chainPath, keyPath: change.keyPath }
          return change.id === undefined ? client.post(resource, files) : client.put(`${resource}/${change.id}`, files)
        }
        case "issue":
          return client.post(`${resource}/self-signed`, { name: change.name, identities: change.identities, days: change.days })
        case "delete":
          return client.delete(`${resource}/${change.id}`)
        case "bind":
          return client.post(`${resource}/bindings`, { ...change.binding, expectedCertificateId: change.expectedCertificateId })
        case "unbind":
          return client.delete(`${resource}/bindings`, { data: change.binding })
      }
    },
    onSuccess: async () => {
      await Promise.all([
        cache.invalidateQueries({ queryKey: key }),
        cache.invalidateQueries({ queryKey: ["panel", "certificate"] }),
      ])
    },
  })
}

export function useDownloadCatalogCertificate(id: number) {
  return useMutation({
    mutationFn: async (chain: boolean) => {
      const file = chain ? "chain.pem" : "leaf.pem"
      const response = await client.get<Blob>(`${resource}/${id}/${file}`, { responseType: "blob" })
      const url = URL.createObjectURL(response.data)
      const link = document.createElement("a")
      link.href = url
      link.download = `certificate-${id}${chain ? "-chain" : ""}.pem`
      link.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 10000)
    },
  })
}
