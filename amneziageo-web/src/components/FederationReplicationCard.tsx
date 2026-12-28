import { ValidationMessage } from "@/components/FormValidation"
import { RequestProblem } from "@/components/RequestProblem"
import { useId, useRef, useState } from "react"
import type { FederationReplication } from "@/api/federation"
import { alignSubscriptions, selection } from "@/components/replicaTree"
import { SubscriptionTree } from "@/components/SubscriptionTree"
import { Dialog } from "@/components/Dialog"
import { sectionTitle } from "@/components/peerDraft"
import type { ReplicaDraft, ReplicaSection } from "@/components/peerDraft"
import { card, field, label, primary, tool } from "@/components/styles"
import type { CreatedLinks } from "@/components/usePeerEditor"
import { useText } from "@/i18n"

type Copy = ReplicaSection & {
  current?: FederationReplication
  limit: number
  sending: boolean
  error: unknown
  draft?: ReplicaDraft
}

function initial({ role, view, draft, current }: Copy) {
  const saved = current?.clientIds ?? []
  const savedGroups = current?.groups.filter((one) => one.grantId !== null) ?? []
  return draft ?? {
    role, view, clientIds: saved,
    groups: savedGroups.map(selection),
    expectedClientIds: saved,
    expectedGroupIds: savedGroups.flatMap((one) => one.grantId ?? []),
    expectedLinkVersion: current?.linkVersion ?? "",
  }
}

export function FederationReplicationCard(props: Copy & {
  own: boolean
  companion?: Copy
  setDraft: (draft: ReplicaDraft) => void
  pending: boolean
}) {
  const { role, current, limit, sending, setDraft, pending, companion, own } = props
  const t = useText()
  const heading = useId()
  const title = role === "subscriptions" ? "federation.publicSubscriptions" : sectionTitle(props)
  const [filter, setFilter] = useState("")
  const edit = initial(props)
  const { clientIds: picked, groups } = edit
  const pickedSet = new Set(picked)
  const count = picked.length + groups.length
  const showLimited = !sending || count >= limit
  const matches = filter.trim().toLocaleLowerCase()
  const options = current?.choices.filter((one) => !matches || one.name.toLocaleLowerCase().includes(matches)
    || one.interfaceName.toLocaleLowerCase().includes(matches)) ?? []

  function toggle(clientId: number) {
    setDraft({
      ...edit,
      clientIds: pickedSet.has(clientId) ? picked.filter((id) => id !== clientId) : [...picked, clientId],
    })
  }

  const copies = companion ? [props, companion] : [props]
  const error = copies.find((one) => !one.current && one.error)?.error
  const ready = copies.every((one) => !!one.current)
  if (ready && role === "subscriptions") {
    const aligned = alignSubscriptions(copies.map((one) => one.current!))
    if (!aligned) { return <p role="alert" className="text-sm text-alarm"><ValidationMessage>{t("federation.replicaChanged")}</ValidationMessage></p> }
    return <SubscriptionTree title={t(title)} own={own} sources={copies.map((one, index) => ({
      current: aligned[index], edit: initial(one), limit: one.limit,
    }))} sending={sending} pending={pending} setDraft={setDraft} />
  }

  return <section className={`min-w-0 space-y-3 p-4 ${card}`} aria-labelledby={heading} aria-busy={pending}>
    <h2 id={heading} className="text-sm font-semibold text-ink">{t(title)}</h2>
    {!ready && <p role={error ? "alert" : "status"} className={error ? "text-sm text-alarm" : "text-sm text-muted"}>
      {error ? <RequestProblem error={error} /> : t("apiTokens.loading")}
    </p>}
    {ready && current && <>
      <fieldset className="min-w-0 space-y-2" disabled={pending}>
        <legend className={label}>{t("federation.replicaOptions", { count, limit })}</legend>
        {current.choices.length > 8 && <input type="search" aria-label={t("action.search")} placeholder={t("action.search")}
          value={filter} onChange={(event) => setFilter(event.target.value)} className={field} />}
        {options.length > 0 && <div>
          <ul className="max-h-64 divide-y divide-line overflow-y-auto rounded-lg border border-line">
            {options.map((one) => {
              const active = pickedSet.has(one.clientId)
              return <li key={one.clientId}>
                <label className="flex items-center gap-2 px-3 py-2 text-sm text-ink">
                  <input type="checkbox" className="size-4 shrink-0 accent-brand"
                    checked={active} disabled={!active && (!one.available || showLimited)}
                    onChange={() => toggle(one.clientId)} />
                  <span className="min-w-0 break-words">
                    {one.name} <span className="text-xs text-muted">{one.interfaceName}
                      {!one.available && ` · ${t("clientInfo.unavailable")}`}
                    </span>
                  </span>
                </label>
              </li>
            })}
          </ul>
        </div>}
        {options.length === 0 &&
          <p className="text-sm text-muted">{t("federation.noReplicaConfigurations")}</p>}
      </fieldset>
    </>}
  </section>
}

export function ReplicaLinks({ created, onClose }: { created: CreatedLinks[]; onClose: () => void }) {
  const t = useText()
  const { role, view } = created[0]
  const title = view === "public" ? "federation.replicaPublicLinks"
    : role === "amnezia" ? "federation.replicaConfigLinks" : "federation.replicaLinks"
  return <Dialog title={t(created.length > 1 ? "federation.replicaLinksOnce" : title)} onClose={onClose} actions={
    <button type="button" className={primary} onClick={onClose}>{t("apiTokens.done")}</button>
  }>
    <div className="max-h-[55vh] space-y-3 overflow-y-auto">
      {created.length === 1 && <p>{t("federation.replicaLinksOnce")}</p>}
      {created.map((section) => <div key={section.role + section.view} className="space-y-2">
        {created.length > 1 && <p className="font-medium">{t(sectionTitle(section))}</p>}
        {section.links.map((link) => <ReplicaLink key={link.groupId ?? link.clientId} url={link.url} name={link.name} />)}
      </div>)}
    </div>
  </Dialog>
}

function ReplicaLink({ url, name }: { url: string; name: string }) {
  const t = useText()
  const id = useId()
  const input = useRef<HTMLInputElement>(null)
  const [copied, setCopied] = useState(false)

  async function copy() {
    try {
      await navigator.clipboard.writeText(url)
      setCopied(true)
    } catch {
      input.current?.focus()
      input.current?.select()
    }
  }

  return <div className="space-y-1">
    <label htmlFor={id} className={label}>{name}</label>
    <div className="flex min-w-0 flex-wrap items-center gap-2">
      <input id={id} ref={input} className={`min-w-0 flex-1 font-mono ${field}`} value={url} readOnly spellCheck={false} />
      <button type="button" className={tool} onClick={() => void copy()} aria-live="polite">
        {t(copied ? "apiTokens.copied" : "apiTokens.copy")}
      </button>
    </div>
  </div>
}
