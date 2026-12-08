import { useState } from "react"
import { Link } from "react-router-dom"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import type { EditorNavigation } from "@/components/EditorExit"
import { complaint } from "@/api/auth"
import type { BalanceStrategy, BalancerDraft } from "@/api/balancers"
import { useDnsDefaults } from "@/api/trafficRules"
import { DnsPolicyView } from "@/components/EffectiveDns"
import { dnsPolicy } from "@/components/dnsPolicy"
import { useOutbounds } from "@/api/outbounds"
import { ChannelState } from "@/components/RouteStates"
import { LinkedProxy } from "@/components/LinkedProxy"
import { connectionCaption, connectionRoot, connectionsOf } from "@/components/outboundConnections"
import { Line, ListLine, Part, Switch } from "@/components/fields"
import { WayUse } from "@/components/Holders"
import { wayTo } from "@/components/members"
import { danger, field, footer, label, primary, quiet, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { same } from "@/store/draftSlice"

export function BalancerForm({
  start,
  self,
  pending,
  error,
  onSave,
  onCancel,
  onClose,
  onRemove,
}: {
  start: BalancerDraft
  self?: string
  pending: boolean
  error: unknown
  onSave: (draft: BalancerDraft, leave: EditorNavigation) => void
  onCancel: () => void
  onClose: () => void
  onRemove?: () => void
}) {
  const t = useText()
  const language = useLanguage()
  const outbounds = useOutbounds()
  const defaults = useDnsDefaults()
  const [draft, setDraft] = useState(start)
  const all = outbounds.data ?? []
  const roots = all.filter((one) => one.parentId == null)
  const free = (name: string) => !draft.members.includes(name)
  const edited = !same(draft, start)
  const { leave, prompt } = useEditorExit(edited, pending)
  const previewName = draft.name || self || "balance"
  const preview = { ...draft, id: 0, position: 0, name: previewName, createdUtc: "", updatedUtc: "", state: {
    isLive: true,
    members: draft.members.map((name) => {
      const one = outbounds.data?.find((item) => item.name === name)
      return { name, isKnown: one !== undefined, isEnabled: one?.isEnabled ?? false, isAlive: one?.state?.carries ?? false, mark: one?.mark ?? 0 }
    }),
  } }
  const policy = dnsPolicy({ dnsMode: "default", dns: [], dnsMembers: {} },
    { action: "out", outbound: previewName }, outbounds.data ?? [], [preview], defaults.data?.servers ?? [])

  function put(change: Partial<BalancerDraft>) {
    const next = { ...draft, ...change }
    if (change.members !== undefined) {
      next.proxyChoices = Object.fromEntries(Object.entries(next.proxyChoices ?? {}).filter(([name]) => next.members.includes(name)))
    }
    setDraft(next)
  }

  function shift(at: number, step: number) {
    const members = [...draft.members]
    const next = at + step
    ;[members[at], members[next]] = [members[next], members[at]]
    put({ members })
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={onClose} pending={pending} />
      <Part title={t("balancers.partMain")}>
        <div className="sm:col-span-2">
          <Switch
            id="balancer-enabled"
            caption={t("balancers.enabled")}
            value={draft.isEnabled}
            onChange={(isEnabled) => put({ isEnabled })}
          />
        </div>

        <Line
          id="balancer-name"
          caption={t("balancers.name")}
          value={draft.name}
          onChange={(name) => put({ name })}
        />

        <div>
          <label className={label} htmlFor="balancer-strategy">
            {t("balancers.strategy")}
          </label>
          <select
            id="balancer-strategy"
            value={draft.strategy}
            onChange={(e) => put({ strategy: e.target.value as BalanceStrategy })}
            className={`mt-1 ${field}`}
          >
            <option value="priority">{t("balancers.priority")}</option>
            <option value="random">{t("balancers.random")}</option>
            <option value="best">{t("balancers.best")}</option>
          </select>
        </div>

        <div className="sm:col-span-2">
          <span className={label}>{t("balancers.members")}</span>
          <div className="mt-1 rounded border border-line">
            {draft.members.map((name, at) => {
              const selected = all.find((one) => one.name === name)
              const root = selected === undefined ? undefined : connectionRoot(selected, all)
              const options = root === undefined ? [] : connectionsOf(root, all).filter((one) => one.name === name || free(one.name))
              const next = options.find((one) => one.name !== name)
              const to = wayTo(name, all, [])
              const title = root?.kind === "local" ? t("rules.actionDirect") + " (" + name + ")" : root?.name ?? name
              return <div key={name} className="flex flex-wrap items-center justify-between gap-2 border-b border-line px-3 py-2 text-sm text-ink last:border-b-0">
                {to === undefined ? <span>{title}</span> : <Link to={to} className="text-brand-ink hover:text-brand-lit">{title}</Link>}
                {root !== undefined && root.kind !== "local" &&
                  <select aria-label={t("outbounds.connection")} value={name} className={"min-w-0 flex-1 " + field}
                    onChange={(event) => put({ members: draft.members.map((member, index) => index === at ? event.target.value : member) })}>
                    {options.map((one) => <option key={one.id} value={one.name}>{connectionCaption(t, one)}</option>)}
                  </select>}
                {selected !== undefined && <span className="text-xs"><ChannelState outbound={selected} t={t} language={language} /></span>}
                <span className="flex gap-1">
                  {next !== undefined && <button type="button" className={quiet}
                    title={t("outbounds.duplicateConnection")} aria-label={t("outbounds.duplicateConnection")}
                    onClick={() => put({ members: [...draft.members.slice(0, at + 1), next.name, ...draft.members.slice(at + 1)] })}>
                    ⧉
                  </button>}
                  <button type="button" onClick={() => shift(at, -1)} disabled={at === 0} className={quiet}>↑</button>
                  <button type="button" onClick={() => shift(at, 1)} disabled={at === draft.members.length - 1} className={quiet}>↓</button>
                  <button type="button" onClick={() => put({ members: draft.members.filter((one) => one !== name) })} className={quiet}>✕</button>
                </span>
                {selected && <div className="basis-full"><LinkedProxy outbound={selected} value={draft.proxyChoices?.[name]}
                  onChange={(value) => put({ proxyChoices: { ...draft.proxyChoices, [name]: value } })} /></div>}
              </div>
            })}

            {all.some((one) => free(one.name)) && (
              <div className="border-t border-line p-2">
                <label className={label} htmlFor="balancer-member">{t("balancers.addMember")}</label>
                <select
                  id="balancer-member"
                  value=""
                  onChange={(e) => put({ members: [...draft.members, e.target.value] })}
                  className={`mt-1 ${field}`}
                >
                  <option value="">{t("balancers.pick")}</option>
                  {roots.map((root) => {
                    if (root.kind === "local") {
                      return free(root.name) && <option key={root.id} value={root.name}>{t("rules.actionDirect")} ({root.name})</option>
                    }

                    const options = connectionsOf(root, all).filter((one) => free(one.name))
                    return options.length > 0 && <optgroup key={root.id} label={root.name}>
                      {options.map((one) => <option key={one.id} value={one.name}>{connectionCaption(t, one)}</option>)}
                    </optgroup>
                  })}
                </select>
              </div>
            )}
          </div>
        </div>
      </Part>

      <Part title={t("tab.dns")}>
        <div className="sm:col-span-2"><ListLine id="balancer-dns" caption={<>{t("routing.balancerDns")}<span className="mt-1 block font-normal">{t("balancers.dnsHint")}</span></>} value={draft.dns} onChange={(dns) => put({ dns })} /></div>
        <div className="sm:col-span-2"><DnsPolicyView policy={policy} /></div>
      </Part>

      {self !== undefined && <WayUse name={self} ruleLinks={draft.ruleLinks} onRuleLinks={(ruleLinks) => put({ ruleLinks })} />}

      {error !== null && error !== undefined && (
        <div className="text-sm text-alarm">{t(complaint(error) as TextKey)}</div>
      )}

      <div className={footer}>
        {onRemove !== undefined && (
          <button type="button" onClick={onRemove} className={`mr-auto ${danger}`}>
            {t("balancers.remove")}
          </button>
        )}
        <button type="button" onClick={onCancel} disabled={!edited || pending} className={secondary}>
          {t("balancers.cancel")}
        </button>
        <button
          type="button"
          onClick={() => onSave(draft, leave)}
          disabled={!edited || pending || draft.name.length === 0 || draft.members.length === 0 || draft.ruleLinks?.some((one) => !one.action)}
          className={primary}
        >
          {pending ? t("balancers.busy") : t("balancers.save")}
        </button>
      </div>
      {prompt}
    </div>
  )
}
