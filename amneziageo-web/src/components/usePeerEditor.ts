import { useState } from "react"
import { useQueries, useQueryClient } from "@tanstack/react-query"
import {
  peerKey, replicationKey, replicationQuery, saveFederationPolicy, saveFederationReplication, summaryKey,
} from "@/api/federation"
import type {
  FederationPeer, FederationPolicy, FederationReplicaLink, FederationReplication, FederationRole, RoleDirection,
} from "@/api/federation"
import { addsAccess, policyChanged, remainingLimit, sameSection, selectionDelta, staleSelection, updateSelections } from "@/components/peerDraft"
import type { ReplicaDraft, ReplicaSection } from "@/components/peerDraft"
import type { TextKey } from "@/i18n"

export interface CreatedLinks extends ReplicaSection {
  links: (FederationReplicaLink & { name: string })[]
}

export function usePeerEditor(peer: FederationPeer, services: RoleDirection[], installed: FederationRole[],
  policy: FederationPolicy | undefined, canReplicate: boolean) {
  const cache = useQueryClient()
  const [draft, setDraft] = useState<FederationPolicy | null>(null)
  const [edits, setEdits] = useState<ReplicaDraft[]>([])
  const [confirm, setConfirm] = useState(false)
  const [created, setCreated] = useState<CreatedLinks[]>([])
  const [saving, setSaving] = useState<"policy" | "replicas" | null>(null)
  const [failure, setFailure] = useState<{ error: unknown; section?: ReplicaSection; partial: boolean } | null>(null)
  const { serverId, pairedAt } = peer
  const edit = draft ?? policy
  const stale = draft !== null && draft.revision !== policy?.revision
  const trustChanges = draft?.roles.filter((one) =>
    one.own !== policy?.roles.find((item) => item.role === one.role)?.own) ?? []

  const available: ReplicaSection[] = []
  if (canReplicate) {
    for (const { role, direction, profiles } of services) {
      if ((role !== "subscriptions" && role !== "amnezia") || !(profiles ?? role === "subscriptions")
        || !installed.includes(role) || direction === "receive") { continue }
      const saved = policy?.roles.find((one) => one.role === role)
      if (!saved?.sendCatalog) { continue }
      available.push({ role, view: "public" })
      if (saved.own) { available.push({ role, view: "full" }) }
    }
  }

  const queries = useQueries({ queries: available.map(({ role, view }) => replicationQuery(serverId, role, view)) })
  const changes = edits.filter((item) => item.view !== "full" || !trustChanges.some((one) => one.role === item.role && !one.own))
    .sort((a, b) => selectionDelta(a) - selectionDelta(b))
  const sections = available.map((section, index) => {
    const { data: current, error } = queries[index]
    const target = edit?.roles.find((role) => role.role === section.role)
    const selection = changes.find((item) => sameSection(section, item))
    const editing = section.role === "subscriptions" ? changes.some((item) => item.role === section.role) : !!selection
    return {
      ...section, current, error, draft: selection,
      sending: !!target?.sendCatalog,
      limit: remainingLimit(section, current?.limit ?? 0, changes),
      visible: (section.view === "public" || target?.own) && (target?.sendCatalog || editing),
    }
  })
  const grants = changes.filter(addsAccess)
  const dirty = draft !== null || edits.length > 0
  const issue = changes.map<TextKey | null>((item) => {
    const section = sections.find((candidate) => sameSection(candidate, item))
    if (!section || staleSelection(item, section.current)) { return "federation.replicaChanged" }
    if (!section.sending && addsAccess(item)) { return "federation.enableSend" }
    if (item.clientIds.length + item.groups.length > section.limit) { return "federation.replicaInvalidSelection" }
    return null
  }).find(Boolean)
  const canSave = !saving && !stale && !issue && !!policy && (draft !== null || changes.length > 0)

  function setPolicy(next: FederationPolicy) {
    if (policy) { setDraft(policyChanged(next, policy) ? next : null) }
  }

  function reset() {
    setDraft(null)
    setEdits([])
    setFailure(null)
    setConfirm(false)
  }

  async function saveSelection(selection: ReplicaDraft) {
    const { role, view, clientIds, expectedClientIds, expectedLinkVersion, groups, expectedGroupIds } = selection
    const key = replicationKey(serverId, role, view)
    const result = await saveFederationReplication(serverId, role, view, clientIds, expectedClientIds,
      expectedLinkVersion, groups, expectedGroupIds)
    const current = cache.getQueryData<FederationReplication>(key)
    const links = result.links.map((link) => ({
      ...link,
      name: (link.groupId ? result.groups.find((one) => one.grantId === link.groupId)?.members
        .map((member) => member.name).join(", ") :
        current?.choices.find((one) => one.clientId === link.clientId)?.name) || `#${link.clientId}`,
    }))
    if (links.length) { setCreated((previous) => [...previous, { role, view, links }]) }
    setEdits((previous) => previous.filter((item) => !sameSection(item, selection)))
    await cache.cancelQueries({ queryKey: key })
    cache.setQueryData<FederationReplication>(key, (previous) =>
      previous && { ...previous, clientIds: result.clientIds, groups: result.groups })
  }

  async function save() {
    if (!canSave) { return }
    setConfirm(false)
    setFailure(null)
    let section: ReplicaSection | undefined
    let partial = false
    try {
      // Replica selections are bound to the current policy revision.
      for (const selection of changes) {
        setSaving("replicas")
        section = selection
        await saveSelection(selection)
        partial = true
      }
      if (draft) {
        section = undefined
        setSaving("policy")
        const updated = await saveFederationPolicy(serverId, pairedAt, draft)
        await cache.cancelQueries({ queryKey: peerKey })
        cache.setQueryData<FederationPeer[]>(peerKey, (previous) => previous?.map((one) =>
          one.serverId === serverId && one.pairedAt === pairedAt ? updated : one))
        for (const { role } of trustChanges) {
          if (role === "subscriptions" || role === "amnezia") {
            cache.removeQueries({ queryKey: replicationKey(serverId, role, "full") })
          }
        }
        void cache.invalidateQueries({ queryKey: summaryKey })
        void cache.invalidateQueries({ queryKey: ["federation", "recovery", serverId] })
      }
      reset()
    } catch (error) {
      setFailure({ error, section, partial })
    } finally {
      await cache.invalidateQueries({ queryKey: ["federation", "replication", serverId] })
      void cache.invalidateQueries({ queryKey: peerKey })
      setSaving(null)
    }
  }

  return {
    edit, setPolicy, sections: sections.filter((one) => one.visible), dirty, stale, saving, failure, issue, canSave,
    confirm, setConfirm, grants, trustChanges, created, setCreated,
    update: (next: ReplicaDraft) => setEdits((previous) => updateSelections(previous, next)),
    reset, save,
  }
}
