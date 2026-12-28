import type { FederationReplicaChoice, FederationReplicaGroup, FederationReplicaGroupSelection, FederationReplication } from "@/api/federation"
import type { ReplicaDraft } from "@/components/peerDraft"

export function selection({ anchorClientId, grantId, version }: FederationReplicaGroup): FederationReplicaGroupSelection {
  return { anchorClientId, grantId, version }
}

function keyOf(group: FederationReplicaGroupSelection) {
  return group.grantId ?? `new-${group.anchorClientId}`
}

export interface Branch {
  key: string
  name: string
  group?: FederationReplicaGroup
  members: FederationReplicaChoice[]
  matches: FederationReplicaChoice[]
  whole: boolean
  checked: boolean
  partial: boolean
  marked: number
  individual: number
}

// Align public and full permissions by subscription membership, preserving the grant IDs of each copy.
export function alignSubscriptions(sources: FederationReplication[]) {
  if (sources.length < 2) { return sources }
  const choices = new Map<number, FederationReplicaChoice>()
  const groups = new Map<string, FederationReplicaGroup>()
  const membership = new Map<number, string>()
  for (const source of sources) {
    for (const item of source.choices) { choices.set(item.clientId, item) }
    for (const group of source.groups) {
      for (const item of group.members) {
        const version = membership.get(item.clientId)
        if (version && version !== group.version) { return null }
        membership.set(item.clientId, group.version)
      }
      groups.set(group.version, group)
    }
  }
  return sources.map((source) => {
    const byId = new Map(source.choices.map((item) => [item.clientId, item]))
    const byVersion = new Map(source.groups.map((group) => [group.version, group]))
    const choice = (item: FederationReplicaChoice) => ({
      ...item, available: byId.get(item.clientId)?.available ?? false,
    })
    return {
      ...source,
      choices: [...choices.values()].map(choice),
      groups: [...groups.values()].map((group) => {
        const actual = byVersion.get(group.version)
        if (!actual) {
          return { ...group, grantId: null, available: false, members: group.members.map(choice) }
        }
        const members = new Map(actual.members.map((item) => [item.clientId, item]))
        return { ...actual, members: group.members.map((item) => ({
          ...item, available: members.get(item.clientId)?.available ?? false,
        })) }
      }),
    }
  })
}

export function subscriptionTree(current: FederationReplication, edit: ReplicaDraft, search: string, device: string,
  type = "", own = false) {
  const query = search.trim().toLowerCase()
  const filtered = Boolean(query || device || type)
  const matchesType = !type || type === (own ? "own" : "trusted")
  const grouped = new Set(current.groups.flatMap((group) => group.members.map((one) => one.clientId)))
  const wholeKeys = new Set(edit.groups.map(keyOf))
  const selected = new Set(edit.clientIds)
  const interfaces = new Set<string>()
  const branches: Branch[] = []
  const hidden = new Set<number>()
  let found = 0
  let marked = 0

  function append(members: FederationReplicaChoice[], group?: FederationReplicaGroup) {
    const key = group ? keyOf(group) : "single"
    const whole = wholeKeys.has(key)
    const name = group && members.length ? members[0].name + (members.length > 1 ? ` +${members.length - 1}` : "") : ""
    const matchesGroup = name.toLowerCase() === query
    const matches = members.filter((one) => {
      if (one.interfaceName) { interfaces.add(one.interfaceName) }
      return matchesType && (!device || one.interfaceName === device) &&
        (!query || matchesGroup || one.name.toLowerCase().includes(query))
    })
    const individual = members.filter((one) => selected.has(one.clientId)).length
    const count = whole ? matches.length : matches.filter((one) => selected.has(one.clientId)).length
    if (filtered && members.length !== matches.length) {
      const shown = new Set(matches.map((item) => item.clientId))
      for (const item of members) {
        if (!shown.has(item.clientId) && (whole || selected.has(item.clientId))) { hidden.add(item.clientId) }
      }
    }
    if (!matches.length && (filtered || !group)) { return }
    const selectable = matches.filter((one) => one.available || selected.has(one.clientId)).length
    const checked = whole || ((filtered || !group?.available) && count > 0 && count === selectable)
    branches.push({ key, name, group, members, matches, whole, checked, partial: !checked && count > 0, marked: count, individual })
    found += matches.length
    marked += count
  }

  for (const group of current.groups) { append(group.members, group) }
  append(current.choices.filter((one) => !grouped.has(one.clientId)))
  const actionable = branches.filter((one) => one.whole || one.matches.some((row) => row.available || selected.has(row.clientId)))
  const checked = actionable.length > 0 && actionable.every((one) => one.checked)
  return {
    branches, filtered, selected, hidden, found, checked, partial: !checked && marked > 0,
    interfaces: [...interfaces].sort((a, b) => a.localeCompare(b, undefined, { numeric: true })),
    disabled: !actionable.length,
  }
}

export function changeAccess(edit: ReplicaDraft, scope: Branch[], filtered: boolean, value: boolean,
  limit: number, row?: FederationReplicaChoice) {
  const ids = new Set(edit.clientIds)
  const groups = new Map(edit.groups.map((group) => [keyOf(group), group]))
  let split = false
  for (const branch of scope) {
    const { group, members, matches, key, whole } = branch
    if (!row && !filtered && group && (group.available || whole)) {
      if (value && whole) { continue }
      if (value) { groups.set(key, selection(group)) }
      else { groups.delete(key) }
      for (const member of members) { ids.delete(member.clientId) }
      continue
    }
    if (whole) {
      if (value) { continue }
      groups.delete(key)
      const removed = new Set(row ? [row.clientId] : matches.map((one) => one.clientId))
      for (const member of members) {
        if (removed.has(member.clientId)) { ids.delete(member.clientId) }
        else if (member.available) { ids.add(member.clientId) }
        else if (filtered && !ids.has(member.clientId) && !matches.includes(member)) {
          return { error: "federation.treeHiddenUnavailable" } as const
        }
      }
      split ||= members.length > removed.size
    } else {
      for (const member of row ? [row] : matches) {
        if (!value) { ids.delete(member.clientId) }
        else if (member.available) { ids.add(member.clientId) }
      }
    }
  }
  if (ids.size + groups.size > limit) { return { error: "federation.treeLimit" } as const }
  return { next: { ...edit, clientIds: [...ids], groups: [...groups.values()] }, split }
}
