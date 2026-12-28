import { ValidationMessage } from "@/components/FormValidation"
import { useId, useRef, useState } from "react"
import type { FederationReplication } from "@/api/federation"
import { Find } from "@/components/fields"
import { sectionTitle } from "@/components/peerDraft"
import type { ReplicaDraft } from "@/components/peerDraft"
import { changeAccess, subscriptionTree } from "@/components/replicaTree"
import type { Branch } from "@/components/replicaTree"
import { card, field } from "@/components/styles"
import { useText } from "@/i18n"
import type { Text } from "@/i18n"

const rowHeight = "min-h-9.5 pointer-coarse:min-h-11"
const row = `flex min-w-0 items-center gap-2.5 [overflow-wrap:anywhere] ${rowHeight}`
const columns = "grid min-w-0 grid-cols-2 items-center gap-x-2 pr-3 @[540px]:grid-cols-[minmax(0,1fr)_8rem_7rem]"

function Check({ name, checked, partial = false, disabled, change, description }: {
  name: string
  checked: boolean
  partial?: boolean
  disabled: boolean
  change: (value: boolean) => void
  description?: string
}) {
  return <input type="checkbox" className="size-4 shrink-0 accent-brand disabled:opacity-50"
    aria-label={name} aria-describedby={description} checked={checked} disabled={disabled}
    ref={(input) => { if (input) { input.indeterminate = partial } }}
    onChange={(event) => change(event.target.checked)} />
}

function summary(branch: Branch, filtered: boolean, t: Text) {
  const size = branch.members.length
  if (filtered) { return t("federation.treeShown", { count: branch.matches.length, size }) }
  if (branch.whole) {
    const text = t("federation.treeWhole", { size })
    return branch.individual ? text + " · " + t("federation.treeExtra", { count: branch.individual }) : text
  }
  if (branch.group && branch.marked === size && size) { return t("federation.treeSeparate") }
  return t("federation.treeMarked", { count: branch.marked, size })
}

interface Source {
  current: FederationReplication
  limit: number
  edit: ReplicaDraft
}

export function SubscriptionTree({ title, own, sources, sending, pending, setDraft }: {
  title: string
  own: boolean
  sources: Source[]
  sending: boolean
  pending: boolean
  setDraft: (next: ReplicaDraft) => void
}) {
  const t = useText()
  const heading = useId()
  const input = useRef<HTMLInputElement>(null)
  const [query, setQuery] = useState("")
  const [device, setDevice] = useState("")
  const [type, setType] = useState("")
  const [folded, setFolded] = useState<string[]>([])
  const [filteredFolded, setFilteredFolded] = useState<string[]>([])
  const [notice, setNotice] = useState<{ edit: ReplicaDraft; limit: number; message: "federation.treeLimit" | "federation.treeHiddenUnavailable" | "federation.treeSplit" } | null>(null)
  const views = sources.map(({ current, edit, limit }) => ({
    edit, limit, count: edit.groups.length + edit.clientIds.length,
    label: t(edit.view === "full" ? "federation.treeWith" : "federation.treeWithout"),
    tree: subscriptionTree(current, edit, query, device, type, own),
  }))
  const dual = views.length > 1
  const { tree } = views[0]
  const { filtered, branches } = tree
  const count = views.reduce((sum, view) => sum + view.count, 0)
  const limit = Math.min(...views.map((view) => view.limit + count - view.count))
  const hidden = new Set(views.flatMap((view) => [...view.tree.hidden])).size
  const serverType = t(own ? "federation.ownServer" : "federation.trustedServer")
  const selectAll = filtered ? t("federation.treeFound", { count: tree.found }) : t("federation.treeAll")

  function filter(search: string, iface: string, kind: string) {
    setQuery(search)
    setDevice(iface)
    setType(kind)
    setFilteredFolded([])
    setNotice(null)
  }

  function choices(name: string, index?: number, item?: number) {
    return views.map((view) => {
      const { edit, tree } = view
      const branch = index === undefined ? undefined : tree.branches[index]
      const member = item === undefined ? undefined : branch?.matches[item]
      const checked = member ? !!branch?.whole || tree.selected.has(member.clientId) : (branch ?? tree).checked
      const partial = !member && (branch ?? tree).partial
      const unavailable = member ? !member.available : branch ? !branch.matches.some((one) => one.available) : tree.disabled
      const disabled = !checked && (!sending || unavailable || (view.count >= view.limit && (!partial || filtered)))
      const caption = dual ? name + ", " + view.label : name
      function change(value: boolean) {
        const result = changeAccess(edit, branch ? [branch] : tree.branches, filtered, value, view.limit, member)
        if (!result.next) {
          setNotice({ edit, limit, message: result.error })
          return
        }
        setDraft(result.next)
        setNotice(result.split ? { edit: result.next, limit, message: "federation.treeSplit" } : null)
      }
      const check = <Check key={edit.view} name={caption} checked={checked} partial={partial} disabled={disabled}
        change={change} description={branch && !member ? heading + "-info-" + index : undefined} />
      if (!dual) { return check }
      return <label key={edit.view} title={t(sectionTitle(edit))} className={`flex min-w-0 items-center gap-1.5 text-xs font-normal text-muted ${rowHeight}`}>
        {check}{view.label}
      </label>
    })
  }

  const warning = notice?.message !== "federation.treeSplit"

  function toggle(key: string) {
    const update = filtered ? setFilteredFolded : setFolded
    update((keys) => keys.includes(key) ? keys.filter((one) => one !== key) : [...keys, key])
  }

  const Label = dual ? "div" : "label"
  const controls = dual ? "@[690px]:grid @[690px]:grid-cols-[minmax(0,1fr)_6.5rem_6.5rem]" : ""
  const dualName = "min-w-0 @max-[690px]:w-full @max-[690px]:pt-1.5"
  return <section className={`@container min-w-0 p-4 text-sm text-ink ${card}`} aria-labelledby={heading} aria-busy={pending}>
    <div className="mb-3 flex min-h-7 flex-wrap items-center justify-between gap-x-3">
      <h2 id={heading} className="font-semibold">{title}</h2>
      {filtered && <button type="button" className="min-h-7 text-[13px] text-brand hover:underline" disabled={pending}
        onClick={() => { filter("", "", ""); input.current?.focus() }}>{t("federation.resetFilters")}</button>}
    </div>
    <fieldset disabled={pending} className="min-w-0" aria-labelledby={heading}>
      <div className="grid min-w-0 grid-cols-1 gap-2 @[365px]:grid-cols-2 @[620px]:grid-cols-[minmax(0,1fr)_160px_165px] @[620px]:gap-3">
        <Find inputRef={input} value={query} onChange={(value) => filter(value, device, type)}
          placeholder={t("federation.treeSearch")} className="min-w-0 @[365px]:col-span-2 @[620px]:col-span-1" />
        <select className={`min-w-0 ${field}`} value={type} aria-label={t("federation.ownership")}
          onChange={(event) => filter(query, device, event.target.value)}>
          <option value="">{t("federation.treeTypes")}</option>
          <option value="trusted">{t("federation.trustedServer")}</option>
          <option value="own">{t("federation.ownServer")}</option>
        </select>
        <select className={`min-w-0 ${field}`} value={device} aria-label={t("clients.endpointName")}
          onChange={(event) => filter(query, event.target.value, type)}>
          <option value="">{t("clients.everyConfig")}</option>
          {tree.interfaces.map((name) => <option key={name}>{name}</option>)}
        </select>
      </div>
      <div className={`flex flex-wrap items-center justify-between gap-x-3 py-1.5 ${dual
        ? "@[690px]:grid @[690px]:grid-cols-[minmax(0,1fr)_15.5rem] @[690px]:gap-x-2 @[690px]:pr-[13px]" : ""}`}>
        <Label className={`${row} ${controls} flex-wrap gap-y-0 text-[13px]`}>
          {dual && <span className={dualName}>{selectAll}</span>}{choices(selectAll)}{!dual && selectAll}
        </Label>
        <output className="text-xs text-muted tabular-nums @max-[422px]:w-full @[690px]:text-right" aria-live="polite">
          {hidden > 0 && t("federation.treeHidden", { count: hidden }) + " · "}
          {t("federation.treeCount", { count, limit })}
        </output>
      </div>
      <div className="max-h-[30rem] divide-y divide-line overflow-y-auto rounded-lg border border-line">
        {!branches.length ? <p className="px-3 py-6 text-center text-muted">
          {t(filtered ? "table.nothing" : "federation.noReplicaConfigurations")}
        </p> : <div className={`${columns} sticky top-0 z-1 bg-surface py-2 pl-3 text-xs text-muted @max-[540px]:hidden`}>
          <span>{t("federation.treeSearch")}</span>
          <span>{t("federation.ownership")}</span>
          <span className="text-right">{t("clients.endpointName")}</span>
        </div>}
        {branches.map(({ key, group, name: title, matches }, index) => {
          const open = !(filtered ? filteredFolded : folded).includes(key)
          const name = group ? title || t("clientInfo.unavailable") : t("federation.treeSingles")
          const id = heading + "-" + index
          const info = heading + "-info-" + index
          const summaries = views.map((view) => summary(view.tree.branches[index], filtered, t))
          const mixed = dual && summaries[0] !== summaries[1]
          return <div key={key}>
            <div className={`grid grid-cols-[2.25rem_minmax(0,1fr)] items-center pr-3 hover:bg-hover ${dual
              ? "@[690px]:grid-cols-[2.25rem_minmax(0,1fr)_15.5rem]" : "@[690px]:grid-cols-[2.25rem_minmax(0,1fr)_auto]"}`}>
              <button type="button" className={`grid place-items-center self-start rounded-md text-muted hover:text-brand ${rowHeight}`}
                aria-label={t(open ? "federation.treeCollapse" : "federation.treeExpand", { name })}
                aria-expanded={open} aria-controls={id} onClick={() => toggle(key)}>
                <svg className={`size-4 ${open ? "" : "-rotate-90"}`} viewBox="0 0 16 16" fill="none" stroke="currentColor"
                  strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
                  <path d="m4 6 4 4 4-4" />
                </svg>
              </button>
              <Label className={`${row} ${controls} flex-wrap gap-y-0 pr-2 font-semibold`}>
                {dual && <span className={dualName}>{name}</span>}
                {choices(name + (filtered ? ", " + t("federation.treeMatchedOnly") : ""), index)}
                {!dual && <span className="min-w-0 flex-1">{name}</span>}
              </Label>
              <span id={info} className="text-xs text-muted tabular-nums @[690px]:text-right @max-[690px]:col-start-2 @max-[690px]:pb-1.5">
                {mixed ? views.map((view, i) => <span className="block" key={view.edit.view}>
                  {view.label} · {summaries[i]}
                </span>) : summaries[0]}
                {group && !group.available && !dual && " · " + t("clientInfo.unavailable")}
              </span>
            </div>
            <div id={id} role="group" aria-label={name} hidden={!open}>
              {matches.map((member, item) => {
                const available = views.some((view) => view.tree.branches[index].matches[item].available)
                return <Label key={member.clientId} className={`${columns} relative gap-y-0 py-0.5 pl-16 text-[13px] hover:bg-hover
                  before:absolute before:top-0 before:left-11 before:h-1/2 before:w-3.5 before:rounded-bl-md before:border-b before:border-l before:border-line
                  after:absolute after:top-[calc(50%-4px)] after:bottom-0 after:left-11 after:border-l after:border-line last:after:hidden`}>
                  <span className={`${row} ${controls} flex-wrap gap-y-0 @max-[540px]:col-span-2`}>
                    {!dual && choices(member.name, index, item)}
                    <span className={dual ? dualName : "min-w-0 flex-1"}>
                      {member.name}
                      {!available && <span className="text-xs text-muted"> {t("clientInfo.unavailable")}</span>}
                    </span>
                    {dual && choices(member.name, index, item)}
                  </span>
                  <span className="text-xs text-muted @max-[540px]:pb-2">{serverType}</span>
                  <span className="text-right text-xs text-muted [overflow-wrap:anywhere] @max-[540px]:pb-2">{member.interfaceName}</span>
                </Label>
              })}
            </div>
          </div>
        })}
      </div>
      {notice && views.some((view) => view.edit === notice.edit) && notice.limit === limit && <p role={warning ? "alert" : "status"}
        className={`mt-2 text-xs ${warning ? "text-alarm" : "text-muted"}`}>
        <ValidationMessage active={warning}>{t(notice.message, { limit })}</ValidationMessage>
      </p>}
    </fieldset>
  </section>
}
