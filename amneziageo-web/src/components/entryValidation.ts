import type { EntryDraft } from "@/api/routingEntries"
import type { TextKey } from "@/i18n"

export function transportScoped(entry: EntryDraft): boolean {
  return entry.protocol !== "any" || entry.ports.length > 0 || entry.sourcePorts.length > 0
}

function hasScope(entry: EntryDraft): boolean {
  return entry.clients.length > 0 || entry.inbounds.length > 0 || transportScoped(entry)
}

export function targetIssue(draft: EntryDraft, start: EntryDraft, isDefault: boolean, any: boolean): TextKey | null {
  if (isDefault) { return null }
  if (!draft.criterion) { return draft.ruleIds.length ? null : "routing.setNeeded" }
  if (!any) { return draft.criterion.targets.length ? null : "routing.targetNeeded" }

  const storedWildcard = start.name.length > 0 && start.criterion?.targets.length === 0 && !hasScope(start)
  return storedWildcard || hasScope(draft) ? null : "routing.scopeNeeded"
}

export function missingDns({ action, criterion }: EntryDraft): boolean {
  return action !== "block" && criterion?.dnsMode === "custom" && criterion.dns.length === 0
    && !Object.values(criterion.dnsMembers).some((values) => values.length > 0)
}
