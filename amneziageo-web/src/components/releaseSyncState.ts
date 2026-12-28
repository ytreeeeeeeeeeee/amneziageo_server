import type { Text } from "@/i18n"
import type { ReleasePreset, ReleaseSource, Sync, SyncAction, SyncItem, SyncStatus } from "@/api/releaseSync"

export interface SourceProps {
  status: SyncStatus
  item: SyncItem
  sync: Sync
  disabled: boolean
}

export function direction(t: Text, item: SyncItem) {
  if (item.receive && item.send) return "↕ " + t("federation.both")
  if (item.send) return "↑ " + t("federation.send")
  return item.receive ? "↓ " + t("federation.receive") : "—"
}

export function sourceState({ status, item, sync, disabled }: SourceProps) {
  const { change, cancel } = sync
  const pending = change.isPending ? change.variables : undefined
  const cancelling = cancel.isPending || (cancel.isSuccess && pending && "run" in pending) ? cancel.variables : undefined
  const view = releaseSyncState(status, item, pending, disabled || sync.status.isError, cancelling)
  const error = (sourceId(change.variables) === item.id ? change.error : null)
    ?? (cancel.variables === item.id && view.running ? cancel.error : null)
  return { ...view, cancelling: cancelling === item.id, mutationError: error }
}

export function sourceId(action?: SyncAction) {
  if (!action || "preset" in action) return undefined
  if ("run" in action) return action.run
  if ("linked" in action) return action.linked.id
  return action.target
}

export function sourceTitle(item: SyncItem) {
  if (item.kind === "github") {
    return repositoryUrl(item.url)?.slice("https://".length) ?? "GitHub"
  }
  try {
    return new URL(item.url).host
  } catch {
    return "—"
  }
}

export function releaseSyncState(
  status: SyncStatus, item: SyncItem, pending: SyncAction | undefined, locked: boolean, cancelling?: string,
) {
  const running = item.running || (pending && "run" in pending && pending.run === item.id) || cancelling === item.id
  const mayConfigure = !locked && !status.running && !pending && !cancelling
  const permitted = status.available && item.receive && item.enabled
  return {
    running,
    mayConfigure,
    mayRun: permitted && mayConfigure && !running,
    mayCancel: !locked && permitted && running && !cancelling && (item.canCancel || !!pending && "run" in pending && pending.run === item.id),
    last: running || item.cancelled ? null : item.last,
    error: running || item.cancelled ? null : item.error,
  }
}

export function sourcePreference(status: SyncStatus, item: SyncItem, preference: { automatic: boolean } | { enabled: boolean } | { remove: true }): SyncAction {
  if (item.kind === "linked") {
    return { linked: { id: item.id, ...preference } }
  }
  const github = "remove" in preference
    ? status.github.filter((s) => s.url !== item.url)
    : status.github.map((s) => s.url === item.url ? { ...s, ...preference } : s)
  return { automatic: status.automatic, github, target: item.id }
}

export const defaultRepository = "https://github.com/ytreeeeeeeeeeee/amneziageo"
export const maxRepositories = 8

export function repositoryUrl(value: string) {
  const match = /^https:\/\/github\.com\/([a-z0-9-]{1,39})\/([a-z0-9._-]{1,104})\/?$/i.exec(value.trim())
  if (!match || !/^[a-z0-9]+(?:-[a-z0-9]+)*$/i.test(match[1])) {
    return null
  }
  const repo = match[2].toLowerCase().replace(/\.git$/, "")
  return !repo || repo === "." || repo === ".." || repo.length > 100 || repo.endsWith(".git")
    ? null : `https://github.com/${match[1].toLowerCase()}/${repo}`
}

function usableV4(first: number, second: number) {
  return first > 0 && first !== 127 && first < 224 && !(first === 169 && second === 254)
}

function serverHost(host: string) {
  if (host.startsWith("[")) {
    const mapped = /^\[::ffff:([a-f0-9]+):[a-f0-9]+\]$/.exec(host)
    if (mapped) {
      const pair = parseInt(mapped[1], 16)
      return usableV4(pair >> 8, pair & 255)
    }
    return host !== "[::]" && host !== "[::1]" && !/^\[(fe[89ab][a-f0-9]|ff[a-f0-9]{2}):/.test(host)
  }
  if (/^\d+(?:\.\d+){3}$/.test(host)) {
    const [first, second] = host.split(".").map(Number)
    return usableV4(first, second)
  }
  return !/(^|\.)(localhost|github\.com)$/.test(host)
    && host.split(".").every((part) => /^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$/.test(part))
}

export function sourceUrl(source: ReleaseSource) {
  if (source.kind !== "server") {
    return repositoryUrl(source.url)
  }
  const value = source.url.trim()
  if (value.length > 256 || !/^https:\/\/[^/]/i.test(value) || /[\s\\?#@%\p{Cc}]/u.test(value)
    || value.split("/").some((part) => part === "." || part === "..")) {
    return null
  }
  try {
    const url = new URL(value)
    if (url.port === "0" || !serverHost(url.hostname) || !/^[a-z0-9/._-]+$/i.test(url.pathname)) {
      return null
    }
    return url.href.replace(/\/+$/, "")
  } catch {
    return null
  }
}

export function canAddDefault(status: SyncStatus) {
  const preset = status.preset
  return !!preset && status.github.length < maxRepositories && !status.github.some((source) =>
    source.isDefault || sourceUrl(source) === repositoryUrl(preset.source.url))
}

export function presetChanged(status: SyncStatus, offered: ReleasePreset) {
  const current = status.preset
  return !current || current.automatic !== offered.automatic || current.source.url !== offered.source.url
    || current.source.stable !== offered.source.stable || current.source.beta !== offered.source.beta
}

export function switchSource(draft: ReleaseSource, kind: string): ReleaseSource {
  return { kind: kind === "server" ? "server" : "github", url: "", stable: draft.stable, beta: draft.beta }
}

export function editSourceUrl(draft: ReleaseSource, url: string): ReleaseSource {
  const target = { ...draft, url }
  if (sourceUrl(target) !== sourceUrl(draft)) {
    delete target.token
  }
  return target
}

export function validToken(token?: string) {
  return !token || /^[!-~]{1,4096}$/.test(token)
}

export function sourceChange(status: SyncStatus, original?: string, draft?: ReleaseSource) {
  const others = status.github.filter((source) => source.url !== original)
  if (original && others.length === status.github.length) {
    return { error: "clientUpdates.sourceChanged" } as const
  }
  if (!draft) {
    return { action: { automatic: status.automatic, github: others } }
  }

  if (others.length >= maxRepositories) {
    return { error: "clientUpdates.sourceLimit" } as const
  }
  const url = sourceUrl(draft)
  if (!url) {
    return { error: draft.kind === "server" ? "clientUpdates.serverInvalid" : "clientUpdates.repositoryInvalid" } as const
  }
  if (others.some((item) => sourceUrl(item) === url)) {
    return { error: "clientUpdates.repositoryDuplicate" } as const
  }
  if (!draft.stable && !draft.beta) {
    return { error: "clientUpdates.channelRequired" } as const
  }
  if (!validToken(draft.token)) {
    return { error: "clientUpdates.invalidAccessToken" } as const
  }
  const source = { ...draft, url }
  if (original && original !== url) {
    delete source.isDefault
    delete source.hasToken
  }
  const github = original ? status.github.map((item) => item.url === original ? source : item) : [...others, source]
  return { action: { automatic: status.automatic, github } }
}

const installer = /^v\d+(\.\d+){3}(-(beta|test)\.\d+)?:amneziageo[-_.\da-z]+\.(apk|deb|exe)$/i
const authority = /^(?:[a-z\d.-]+|\[[a-f\d:]+\])(?::\d{1,5})?$/i

export function syncAdvice(advice: string, ids: string[], sources: string[], github: ReleaseSource[] = []) {
  const repositories = new Set(github.map((source) => {
    const url = sourceUrl(source)
    return source.kind === "server" && url ? new URL(url).host : url?.slice("https://".length)
  }))
  const details = ids.filter((id) => installer.test(id) || (sources.includes(id) && authority.test(id))
    || repositories.has(id.replace(/:(stable|beta)$/, "")))
  return [advice, ...new Set(details)].join("\n")
}
