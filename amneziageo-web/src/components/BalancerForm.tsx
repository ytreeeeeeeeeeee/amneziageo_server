import { FieldError } from "@/components/FormValidation"
import { FormFooter } from "@/components/FormFooter"
import type { Removal } from "@/components/FormFooter"
import { useState } from "react"
import { Link } from "react-router-dom"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import type { EditorNavigation } from "@/components/EditorExit"
import type { BalanceStrategy, BalancerDraft } from "@/api/balancers"
import { useDnsDefaults } from "@/api/trafficRules"
import { DnsPolicyView } from "@/components/EffectiveDns"
import { dnsPolicy } from "@/components/dnsPolicy"
import { useOutbounds, type Outbound } from "@/api/outbounds"
import { ChannelState } from "@/components/RouteStates"
import { connectionRoot, connectionsOf, proxyAddress } from "@/components/outboundConnections"
import { Line, ListLine, Part, Switch } from "@/components/fields"
import { WayUse } from "@/components/Holders"
import { wayTo } from "@/components/members"
import { field, label, primary, quiet, secondary } from "@/components/styles"
import { useLanguage, useText, type Text } from "@/i18n"
import { same } from "@/store/draftSlice"

function pathKey(one: Outbound, proxy: string) {
  return JSON.stringify([one.id, proxy])
}

function memberPaths(t: Text, one: Outbound, choice?: string) {
  const prefix = one.parentId == null ? "" : one.name + " · "
  const path = (proxy: string, title: string, disabled = false) =>
    ({ key: pathKey(one, proxy), outbound: one, proxy, title: prefix + title, disabled })
  if (one.kind === "local") {
    return [path("", t("rules.actionDirect") + " (" + one.name + ")")]
  }

  const paths = [path("", t("outbounds.mainConnection"))]
  if (one.kind === "ws") {
    const endpoint = URL.canParse(one.proxy) ? new URL(one.proxy).host : ""
    paths.push(path("configured", endpoint ? t("proxies.main") + " " + endpoint + " WebSocket" : t("outbounds.configuredProxy")))
  }
  for (const offer of one.discovery?.offers ?? []) {
    if (offer.compatible) {
      paths.push(path(offer.id, t("proxies.main") + " " + proxyAddress(offer)))
    }
  }
  if (choice && !paths.some((item) => item.proxy === choice)) {
    paths.push(path(choice, t("error.outboundProxyUnavailable"), true))
  }
  return paths
}

export function BalancerForm({
  start,
  self,
  pending,
  error,
  onSave,
  onCancel,
  onClose,
  removal,
}: {
  start: BalancerDraft
  self?: string
  pending: boolean
  error: unknown
  onSave: (draft: BalancerDraft, leave: EditorNavigation) => void
  onCancel: () => void
  onClose: () => void
  removal?: Removal
}) {
  const t = useText()
  const language = useLanguage()
  const outbounds = useOutbounds()
  const defaults = useDnsDefaults()
  const [draft, setDraft] = useState(start)
  const all = outbounds.data ?? []
  const roots = all.filter((one) => one.parentId == null)
  const free = (name: string) => !draft.members.includes(name)
  const paths = new Map(all.map((one) => [one.id, memberPaths(t, one, free(one.name) ? undefined : currentPath(one))]))

  function currentPath(one: Outbound) {
    return draft.proxyChoices?.[one.name] ?? one.discovery?.active ?? (one.kind === "ws" ? "configured" : "")
  }

  function pathOptions(connections: Outbound[]) {
    return connections.flatMap((one) => (paths.get(one.id) ?? []).map((item) =>
      <option key={item.key} value={item.key} disabled={item.disabled}>{item.title}</option>))
  }

  function choosePath(key: string, at = draft.members.length) {
    const selected = [...paths.values()].flat().find((item) => item.key === key)
    if (!selected || selected.disabled) { return }
    const members = [...draft.members]
    members[at] = selected.outbound.name
    const proxyChoices = { ...draft.proxyChoices }
    if (selected.outbound.kind !== "local") {
      proxyChoices[selected.outbound.name] = selected.proxy
    }
    put({ members, proxyChoices })
  }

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
          fault={edited && !draft.name ? t("error.interfaceNameEmpty") : ""}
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
                  <select aria-label={t("outbounds.connection")} value={selected && pathKey(selected, currentPath(selected))} className={"min-w-0 flex-1 " + field}
                    onChange={(event) => choosePath(event.target.value, at)}>
                    {pathOptions(options)}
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
              </div>
            })}

            {all.some((one) => free(one.name)) && (
              <div className="border-t border-line p-2">
                <label className={label} htmlFor="balancer-member">{t("balancers.addMember")}</label>
                <select
                  id="balancer-member"
                  value=""
                  onChange={(e) => choosePath(e.target.value)}
                  className={`mt-1 ${field}`}
                >
                  <option value="">{t("balancers.pick")}</option>
                  {roots.map((root) => {
                    if (root.kind === "local") {
                      return free(root.name) && pathOptions([root])
                    }

                    const options = connectionsOf(root, all).filter((one) => free(one.name))
                    return options.length > 0 && <optgroup key={root.id} label={root.name}>
                      {pathOptions(options)}
                    </optgroup>
                  })}
                </select>
              </div>
            )}
          </div>
          {edited && !draft.members.length && <FieldError>{t("error.noMembers")}</FieldError>}
        </div>
      </Part>

      <Part title={t("tab.dns")}>
        <div className="sm:col-span-2"><ListLine id="balancer-dns" caption={<>{t("routing.balancerDns")}<span className="mt-1 block font-normal">{t("balancers.dnsHint")}</span></>} value={draft.dns} onChange={(dns) => put({ dns })} /></div>
        {draft.members.length > 0 && <div className="sm:col-span-2"><DnsPolicyView policy={policy} /></div>}
      </Part>

      {self !== undefined && <WayUse name={self} ruleLinks={draft.ruleLinks} onRuleLinks={(ruleLinks) => put({ ruleLinks })} />}

      <FormFooter removal={removal} leave={leave} busy={pending} error={error}>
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
      </FormFooter>
      {prompt}
    </div>
  )
}
