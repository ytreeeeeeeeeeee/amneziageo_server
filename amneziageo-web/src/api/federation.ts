import { useQuery } from "@tanstack/react-query"
import { client } from "./client"

export type FederationReplicationRole = "subscriptions" | "amnezia"
export type FederationReplicationView = "public" | "full"
export type FederationRole = "proxy" | "updates" | FederationReplicationRole
export type FederationDirection = "send" | "receive" | "both"

export interface RoleDirection {
  role: FederationRole
  direction: FederationDirection
  profiles?: boolean
}

export interface FederationCatalogItem {
  id: string
  address?: string | null
  port?: number | null
  version?: string | null
  channel?: string | null
  platform?: string | null
  architecture?: string | null
  transport?: string
  requiresAuth?: boolean
  bytes?: number | null
}

export interface FederationCatalog {
  role: FederationRole
  available: boolean
  publishToClients?: boolean
  items: FederationCatalogItem[]
}

export interface FederationExchange {
  enabled: boolean
  lastAttemptAt: string | null
  lastSuccessAt: string | null
  error: string | null
  catalogs: FederationCatalog[]
}

export interface FederationRolePolicy {
  role: FederationRole
  sendCatalog: boolean
  receiveEnabled?: boolean | null
  receiveCatalog: boolean
  own: boolean
  publishToClients: boolean
  receiveReplicas: boolean
  serveReplicas: boolean
  allowRecovery?: boolean
}

export interface FederationPolicy {
  revision: number
  automaticRefresh: boolean
  roles: FederationRolePolicy[]
}

export interface FederationLink {
  enabled: boolean
  status: "pending" | "online" | "stale" | "offline" | "disabled" | "remote-disabled" | "revoked" | "unsupported"
  checkedAt: string | null
}

export interface FederationService {
  role: FederationRole
  lastSuccessAt: string | null
  error: string | null
  subscriptions: number | null
  profiles: number | null
}

export interface FederationPeer {
  serverId: string
  address: string
  roles: RoleDirection[]
  pairedAt: string
  link?: FederationLink
  exchange?: FederationExchange
  services?: FederationService[]
  policy?: FederationPolicy
}

export interface InvitationPreview {
  serverId: string
  address: string
  roles: RoleDirection[]
  expiresAt: string
}

interface CreatedInvitation {
  invitation: string
  expiresAt: string
}

export const peerKey = ["federation", "peers"]
export const summaryKey = ["federation", "servers"]

export type ServerSummary = Pick<FederationPeer, "address" | "serverId" | "roles" | "link"> & {
  exchange?: Pick<FederationExchange, "enabled" | "lastSuccessAt" | "error">
}

const peerQuery = {
  queryKey: peerKey,
  queryFn: async ({ signal }: { signal: AbortSignal }) => (await client.get<FederationPeer[]>("/federation/peers", { signal })).data,
  refetchInterval: 15000,
}

export function useServerList(manage: boolean) {
  return useQuery<ServerSummary[]>(manage ? peerQuery : {
    queryKey: summaryKey,
    queryFn: async ({ signal }) => (await client.get<ServerSummary[]>("/components/peers", { signal })).data,
    refetchInterval: 15000,
  })
}

export function useFederationPeers() {
  return useQuery(peerQuery)
}

export function useFederationRoles() {
  return useQuery({
    queryKey: ["federation", "roles"],
    queryFn: async ({ signal }) => (await client.get<FederationRole[]>("/federation/roles", { signal })).data,
  })
}

export async function createInvitation(address: string, roles: RoleDirection[]) {
  return (await client.post<CreatedInvitation>("/federation/invitations", { address, roles })).data
}

export async function inspectInvitation(invitation: string) {
  return (await client.post<InvitationPreview>("/federation/inspect", { invitation })).data
}

export async function applyInvitation(invitation: string, address: string, roles: RoleDirection[]) {
  return (await client.post<FederationPeer>("/federation/peers", { invitation, address, roles })).data
}

export async function saveFederationPolicy(serverId: string, pairedAt: string, policy: FederationPolicy) {
  return (await client.put<FederationPeer>(`/federation/peers/${encodeURIComponent(serverId)}/policy`, { ...policy, pairedAt })).data
}

export async function checkFederationPeer(serverId: string) {
  return (await client.post<FederationPeer>(`/federation/peers/${encodeURIComponent(serverId)}/check`, null, { timeout: 45000 })).data
}

export async function removeFederationPeer(serverId: string, pairedAt: string) {
  await client.delete(`/federation/peers/${encodeURIComponent(serverId)}`, { params: { pairedAt } })
}

export interface FederationReplicaChoice {
  clientId: number
  name: string
  interfaceName: string
  available: boolean
}

export interface FederationReplicaGroup {
  anchorClientId: number
  grantId: string | null
  version: string
  available: boolean
  members: FederationReplicaChoice[]
}

export interface FederationReplicaGroupSelection {
  anchorClientId: number
  grantId: string | null
  version: string
}

export interface FederationReplication {
  clientIds: number[]
  choices: FederationReplicaChoice[]
  groups: FederationReplicaGroup[]
  limit: number
  linkVersion: string
}

export interface FederationReplicaLink {
  clientId: number
  groupId?: string | null
  url: string
}

interface FederationReplicationSaved {
  clientIds: number[]
  groups: FederationReplicaGroup[]
  links: FederationReplicaLink[]
}

export function replicationKey(serverId: string, role: FederationReplicationRole, view?: FederationReplicationView) {
  const roleKey = ["federation", "replication", serverId, role]
  return view === undefined ? roleKey : [...roleKey, view]
}

export function replicationQuery(serverId: string, role: FederationReplicationRole, view: FederationReplicationView) {
  return {
    queryKey: replicationKey(serverId, role, view),
    queryFn: async ({ signal }: { signal: AbortSignal }) =>
      (await client.get<FederationReplication>(replicationPath(serverId), { signal, params: { role, view } })).data,
  }
}

export async function saveFederationReplication(
  serverId: string, role: FederationReplicationRole, view: FederationReplicationView,
  clientIds: number[], expectedClientIds: number[], expectedLinkVersion: string,
  groups: FederationReplicaGroupSelection[], expectedGroupIds: string[],
) {
  return (await client.put<FederationReplicationSaved>(replicationPath(serverId),
    { clientIds, expectedClientIds, expectedLinkVersion, groups, expectedGroupIds }, { params: { role, view } })).data
}

function replicationPath(serverId: string) {
  return `/federation/peers/${encodeURIComponent(serverId)}/replication`
}

export interface FederationRecoveryOption {
  replicaId: string
  revision: string
  memberId: number | null
  role: FederationReplicationRole
  host: string | null
  clientPublicKey: string | null
  receivedAt: string
}

interface FederationRecoveryIssued {
  code: string
  expiresAt: string
  recoveryPath: string
}

export function useFederationRecoveryOptions(serverId: string) {
  return useQuery({
    queryKey: ["federation", "recovery", serverId],
    queryFn: async ({ signal }) =>
      (await client.get<FederationRecoveryOption[]>(recoveryPath(serverId) + "/options", { signal })).data,
  })
}

export async function issueFederationRecovery(
  serverId: string, { replicaId, memberId, revision }: FederationRecoveryOption, challenge: string,
) {
  return (await client.post<FederationRecoveryIssued>(recoveryPath(serverId), { replicaId, memberId, revision, challenge })).data
}

function recoveryPath(serverId: string) {
  return `/federation/peers/${encodeURIComponent(serverId)}/recovery`
}
