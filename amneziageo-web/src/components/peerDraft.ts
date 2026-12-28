import type {
  FederationPolicy, FederationReplicaGroupSelection, FederationReplication, FederationReplicationRole, FederationReplicationView,
  FederationRole,
} from "@/api/federation"

export interface ReplicaSection {
  role: FederationReplicationRole
  view: FederationReplicationView
}

export interface ReplicaDraft extends ReplicaSection {
  clientIds: number[]
  groups: FederationReplicaGroupSelection[]
  expectedClientIds: number[]
  expectedGroupIds: string[]
  expectedLinkVersion: string
}

export function sameSection(a: ReplicaSection, b: ReplicaSection) {
  return a.role === b.role && a.view === b.view
}

export function sectionTitle({ role, view }: ReplicaSection) {
  if (view === "public") {
    if (role === "amnezia") { return "federation.publicConfigs" }
    return "federation.subscriptionsWithoutKeys"
  }
  return role === "amnezia" ? "federation.configReplication" : "federation.replication"
}

export function addsAccess(edit: ReplicaDraft) {
  return edit.clientIds.some((id) => !edit.expectedClientIds.includes(id))
    || edit.groups.some((group) => group.grantId === null)
}

export function updateSelections(edits: ReplicaDraft[], edit: ReplicaDraft) {
  const others = edits.filter((item) => !sameSection(item, edit))
  const changed = addsAccess(edit) || edit.clientIds.length !== edit.expectedClientIds.length
    || edit.groups.length !== edit.expectedGroupIds.length
  return changed ? [...others, edit] : others
}

export type Permission = "receiveEnabled" | "sendCatalog" | "publishToClients" | "own" | "allowRecovery"

export function changePermission(edit: FederationPolicy, role: FederationRole, permission: Permission, value: boolean): FederationPolicy {
  const roles = edit.roles.map((one) => {
    if (one.role !== role) { return one }
    if (!value && (permission === "receiveEnabled" || permission === "own")) {
      return { ...one, [permission]: false, allowRecovery: false }
    }
    return { ...one, [permission]: value }
  })
  return { ...edit, roles }
}

export function policyChanged(edit: FederationPolicy, policy: FederationPolicy) {
  return edit.roles.some((one) => {
    const current = policy.roles.find((item) => item.role === one.role)
    return current === undefined || (one.receiveEnabled ?? one.receiveCatalog) !== current.receiveCatalog
      || one.sendCatalog !== current.sendCatalog || one.own !== current.own ||
      one.publishToClients !== current.publishToClients || Boolean(one.allowRecovery) !== Boolean(current.allowRecovery)
  })
}

export function selectionDelta(edit: ReplicaDraft) {
  return edit.clientIds.length + edit.groups.length - edit.expectedClientIds.length - edit.expectedGroupIds.length
}

export function remainingLimit(section: ReplicaSection, limit: number, edits: ReplicaDraft[]) {
  const other = edits.find((item) => item.role === section.role && item.view !== section.view)
  return Math.max(0, limit - (other ? selectionDelta(other) : 0))
}

export function staleSelection(edit: ReplicaDraft, saved: FederationReplication | undefined) {
  if (!saved || saved.linkVersion !== edit.expectedLinkVersion) { return true }
  const groups = saved.groups.flatMap((one) => one.grantId ?? [])
  return saved.clientIds.length !== edit.expectedClientIds.length
    || saved.clientIds.some((id) => !edit.expectedClientIds.includes(id))
    || groups.length !== edit.expectedGroupIds.length
    || groups.some((id) => !edit.expectedGroupIds.includes(id))
}
