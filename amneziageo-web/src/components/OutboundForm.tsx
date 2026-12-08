import { useRef, useState } from "react"
import type { ReactNode } from "react"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import type { EditorNavigation } from "@/components/EditorExit"
import { complaint } from "@/api/auth"
import { draftOf, reuseDraft } from "@/api/outbounds"
import { client } from "@/api/client"
import { useOutbounds } from "@/api/outbounds"
import { useImportOutbound } from "@/api/awgOutbounds"
import { useConfigs } from "@/api/configs"
import { useBalancers } from "@/api/balancers"
import { interfaceNameFault, interfaceNameValue } from "@/components/interfaceNames"
import type { Outbound } from "@/api/outbounds"
import type { OutboundDraftBase } from "@/api/outboundContracts"
import type { OutboundDraft, OutboundKind } from "@/api/outbounds"
import { WayUse } from "@/components/Holders"
import { AwgOutboundFields } from "@/components/AwgOutboundFields"
import { InterfaceOutboundFields } from "@/components/InterfaceOutboundFields"
import { Count, Line, ListLine, Part, Switch } from "@/components/fields"
import { danger, field, footer, label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { same } from "@/store/draftSlice"

type HeldDraft = {
  draft: OutboundDraft
  publicKey: string
}

export function OutboundForm({
  start,
  source,
  self,
  pending,
  error,
  onSave,
  onApply,
  onCancel,
  onClose,
  onRemove,
  connections,
  hasProxyToken = false,
}: {
  start: OutboundDraft
  source?: Outbound
  self?: string
  pending: boolean
  error: unknown
  onSave: (draft: OutboundDraft, leave: EditorNavigation) => void
  onApply: (draft: OutboundDraft, leave: EditorNavigation) => Promise<Outbound>
  onCancel: () => void
  onClose: () => void
  onRemove?: () => void
  connections?: ReactNode
  hasProxyToken?: boolean
}) {
  const t = useText()
  const [form, setForm] = useState<HeldDraft & {
    drafts: Partial<Record<OutboundKind, HeldDraft>>
  }>(() => ({
    draft: start,
    publicKey: source !== undefined && (source.kind === "wg" || source.kind === "ws") ? source.publicKey : "",
    drafts: {},
  }))
  const { draft, publicKey } = form
  const tunnel = draft.kind === "wg" || draft.kind === "ws"
  const read = useImportOutbound()
  const outbounds = useOutbounds().data ?? []
  const configs = useConfigs().data ?? []
  const balancers = useBalancers().data ?? []
  const nameCustomized = useRef(self !== undefined)
  const nameChanges = useRef(0)
  const [text, setText] = useState("")
  const [readingFile, setReadingFile] = useState(false)
  const [fileFailed, setFileFailed] = useState(false)
  const [obfuscationRevision, setObfuscationRevision] = useState(0)
  const fileInput = useRef<HTMLInputElement>(null)
  const reading = readingFile || read.isPending
  const [kindPending, setKindPending] = useState(false)
  const [kindError, setKindError] = useState<unknown>(null)
  const edited = !same(draft, start)
  const { leave, prompt } = useEditorExit(edited || text.length > 0, pending || reading)
  const name = interfaceNameFault(t, draft.name, [...outbounds.filter((one) => one.name !== self).map((one) => one.name), ...balancers.map((one) => one.name), ...(self !== undefined && interfaceNameValue(draft.name) === start.name ? [] : configs.map((one) => one.name))])

  function setDraft(next: OutboundDraft) {
    setForm((current) => ({ ...current, draft: next }))
  }

  function setPublicKey(next: string) {
    setForm((current) => ({ ...current, publicKey: next }))
  }

  function put(change: Partial<Omit<OutboundDraftBase, "kind">>) {
    setForm((current) => ({ ...current, draft: { ...current.draft, ...change } }))
  }

  function switchDraft(next: OutboundDraft, nextPublicKey: string) {
    setForm((current) => ({
      draft: {
        ...next,
        name: current.draft.name,
        isEnabled: current.draft.isEnabled,
        dns: current.draft.dns,
        probe: current.draft.probe,
        probeEvery: current.draft.probeEvery,
        closePrivate: current.draft.closePrivate,
        rules: current.draft.rules,
        ruleLinks: current.draft.ruleLinks,
        balancers: current.draft.balancers,
      },
      publicKey: nextPublicKey,
      drafts: {
        ...current.drafts,
        [current.draft.kind]: { draft: current.draft, publicKey: current.publicKey },
      },
    }))
  }

  async function changeKind(kind: OutboundKind) {
    const held = form.drafts[kind]
    const carried = held?.draft ?? reuseDraft(draft, kind)

    if (carried !== null) {
      switchDraft(carried, held?.publicKey ?? publicKey)
      setKindError(null)
      return
    }
    setKindPending(true)
    try {
      const response = await client.get<Outbound>(
        `/outbounds/draft?name=${encodeURIComponent(draft.name)}&kind=${kind}`,
      )
      const fresh = draftOf(response.data)

      switchDraft(fresh, response.data.kind === "wg" || response.data.kind === "ws" ? response.data.publicKey : "")
      setKindError(null)
    } catch (failure) {
      setKindError(failure)
    } finally {
      setKindPending(false)
    }
  }

  async function take(config: string, apply = false) {
    if (!tunnel) { return }
    const revision = nameChanges.current
    const found = await read.mutateAsync({ name: nameCustomized.current ? draft.name : "", config }).catch(() => null)
    if (found === null) {
      return
    }
    const imported = {
      ...draft,
      name: nameChanges.current === revision ? found.name : draft.name,
      kind: draft.kind,
      host: found.host,
      port: found.port,
      service: found.service,
      privateKey: found.privateKey ?? "",
      peerKey: found.peerKey,
      presharedKey: found.presharedKey ?? "",
      address: found.address,
      dns: found.dns ?? [],
      mtu: found.mtu,
      keepalive: found.keepalive,
      obfuscation: found.obfuscation,
    }
    if (apply) {
      const saved = await onApply(imported, leave).catch(() => null)
      if (saved === null) { return }
      setDraft(draftOf(saved))
      if (saved.kind === "wg" || saved.kind === "ws") { setPublicKey(saved.publicKey) }
    } else {
      setDraft(imported)
      setPublicKey(found.publicKey)
    }
    setObfuscationRevision((value) => value + 1)
    setText("")
  }

  async function takeFile(file: File | undefined) {
    if (file === undefined) {
      return
    }

    setReadingFile(true)
    setFileFailed(false)
    read.reset()
    try {
      const config = await file.text()
      setText(config)
      await take(config)
    } catch {
      setFileFailed(true)
    } finally {
      setReadingFile(false)
    }
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={onClose} pending={pending || reading} />
      {tunnel && (
        <Part title={t("outbounds.import")}>
          <div className="sm:col-span-2">
            <label className={label} htmlFor="outbound-config">{t("outbounds.paste")}</label>
            <textarea
              id="outbound-config"
              value={text}
              rows={5}
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => {
                setText(event.target.value)
                setFileFailed(false)
                read.reset()
              }}
              disabled={pending || reading}
              className={`mt-1 font-mono text-xs ${field}`}
            />
          </div>
          <div className="sm:col-span-2 flex flex-wrap justify-end gap-2">
            <input
              ref={fileInput}
              type="file"
              accept=".conf,.ini,.txt,text/plain"
              hidden
              onChange={(event) => {
                const file = event.currentTarget.files?.[0]
                event.currentTarget.value = ""
                void takeFile(file)
              }}
            />
            <button type="button" onClick={() => fileInput.current?.click()} disabled={pending || reading} className={secondary}>
              {t("outbounds.configFile")}
            </button>
            <button type="button" onClick={() => void take(text)} disabled={pending || reading || text.trim().length === 0} className={secondary}>
              {t("outbounds.read")}
            </button>
            <button type="button" onClick={() => void take(text, true)} disabled={pending || reading || text.trim().length === 0} className={primary}>
              {t("outbounds.apply")}
            </button>
          </div>
          {fileFailed && <div className="text-sm text-alarm sm:col-span-2" role="alert">{t("outbounds.configFileError")}</div>}
          {read.error != null && <div className="text-sm text-alarm sm:col-span-2" role="alert">{t(complaint(read.error) as TextKey)}</div>}
        </Part>
      )}
      <Part title={t("outbounds.settings")}>
        <div className="sm:col-span-2">
          <Switch
            id="outbound-enabled"
            caption={t("outbounds.enabled")}
            value={draft.isEnabled}
            onChange={(value) => put({ isEnabled: value })}
          />
        </div>
        <Line
          id="outbound-name"
          caption={t("outbounds.name")}
          value={draft.name}
          wide
          onChange={(value) => {
            nameCustomized.current = true
            nameChanges.current++
            put({ name: value })
          }}
          fault={name}
        />
        <div>
          <label className={label} htmlFor="outbound-kind">
            {t("outbounds.kind")}
          </label>
          <select
            id="outbound-kind"
            disabled={pending || kindPending}
            value={draft.kind}
            onChange={(e) => void changeKind(e.target.value as OutboundKind)}
            className={`mt-1 ${field}`}
          >
            <option value="local">{t("outbounds.kindLocal")}</option>
            <option value="interface">{t("outbounds.kindInterface")}</option>
            <option value="wg">{t("outbounds.kindWg")}</option>
            <option value="ws">{t("outbounds.kindWs")}</option>
          </select>
        </div>
      </Part>

      {connections}

      {self !== undefined && (
        <WayUse
          name={self}
          ruleLinks={draft.ruleLinks}
          onRuleLinks={(ruleLinks) => put({ ruleLinks })}
          balancers={draft.balancers}
          onBalancers={(balancers) => put({ balancers })}
        />
      )}

      <Part title={t("outbounds.probe")}>
        <Line
          id="outbound-probe"
          caption={t("outbounds.probeServer")}
          value={draft.probe}
          onChange={(value) => put({ probe: value })}
        />
        <Count
          id="outbound-probe-every"
          caption={t("outbounds.probeEvery")}
          value={draft.probeEvery}
          onChange={(value) => put({ probeEvery: value })}
        />
      </Part>

      {draft.kind === "local" && <Part title={t("tab.dns")}>
        <ListLine id="outbound-dns" caption={t("outbounds.dns")} value={draft.dns} onChange={(dns) => put({ dns })} wide />
      </Part>}
      {draft.kind === "interface" && <InterfaceOutboundFields draft={draft} setDraft={setDraft} />}
      {(draft.kind === "wg" || draft.kind === "ws") && <AwgOutboundFields
        draft={draft} setDraft={setDraft}
        publicKey={publicKey} setPublicKey={setPublicKey} revision={obfuscationRevision}
        keptProxyId={hasProxyToken && (source?.kind === "wg" || source?.kind === "ws") ? source.proxyId : undefined}
      />}

      {kindError !== null && <div className="text-sm text-alarm">{t(complaint(kindError) as TextKey)}</div>}
      {error !== null && error !== undefined && (
        <div className="text-sm text-alarm">{t(complaint(error) as TextKey)}</div>
      )}

      <div className={footer}>
        {onRemove !== undefined && (
          <button type="button" onClick={onRemove} className={`mr-auto ${danger}`}>
            {t("outbounds.remove")}
          </button>
        )}
        <button type="button" onClick={onCancel} disabled={(!edited && text.length === 0) || pending || reading} className={secondary}>
          {t("outbounds.cancel")}
        </button>
        <button
          type="button"
          onClick={() => onSave(draft, leave)}
          disabled={!edited || pending || kindPending || reading || name.length > 0 || draft.ruleLinks?.some((one) => !one.action)
            || (draft.kind === "interface" && (!draft.interfaceName.trim() || (!draft.ipv4 && !draft.ipv6)))}
          className={primary}
        >
          {pending ? t("outbounds.busy") : t("outbounds.save")}
        </button>
      </div>
      {prompt}
    </div>
  )
}
