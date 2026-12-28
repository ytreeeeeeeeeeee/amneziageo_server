import { useIsMutating } from "@tanstack/react-query"
import { ValidationMessage } from "@/components/FormValidation"
import { FormFooter } from "@/components/FormFooter"
import { RequestProblem } from "@/components/RequestProblem"
import { CheckSpinner } from "@/components/CheckSpinner"
import { useState } from "react"
import { useEditorExit } from "@/components/EditorExit"
import { complaint, reason } from "@/api/auth"
import {
  address,
  draftOf,
  freshToken,
  own,
  useCheckClientUpdates,
  useClientUpdates,
  useSaveClientUpdates,
} from "@/api/clientUpdates"
import type { ClientUpdateDraft, ClientUpdateSource, ClientUpdates as Settings } from "@/api/clientUpdates"
import { useEmbedded } from "@/api/components"
import { useConfigs } from "@/api/configs"
import { useFailure } from "@/api/failure"
import { scopes } from "@/api/scopes"
import { AdminDetails } from "@/components/AdminDetails"
import { ReleaseStorage } from "@/components/ReleaseStorage"
import { ReleaseList } from "@/components/ReleaseList"
import { useReleaseSync } from "@/api/releaseSync"
import { SyncSettings } from "@/components/ReleaseSync"
import { DownloadToken } from "@/components/ReleaseToken"
import { Count, Flag, Line, Part, Regenerate, Shown } from "@/components/fields"
import { socketFault } from "@/components/ports"
import { label, primary, secondary, tool } from "@/components/styles"
import { bytes } from "@/format"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { randomId } from "@/keys"
import { copyText } from "@/qr"
import { holds } from "@/store/authSlice"
import { clientUpdatesDrafted, same } from "@/store/draftSlice"
import { useAppDispatch, useAppSelector } from "@/store/hooks"

export function ClientUpdates() {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const updates = useClientUpdates()
  const failed = useFailure(updates)
  const may = holds(user, scopes.manageClientUpdates)

  if (updates.data === undefined) {
    return failed !== null ? (
      <div className="mt-4 text-sm text-alarm"><RequestProblem error={failed} /></div>
    ) : (
      <div className="mt-4 text-sm text-muted">{t("page.loading")}</div>
    )
  }

  return <Editor settings={updates.data} may={may} />
}

function Editor({ settings, may }: { settings: Settings; may: boolean }) {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const dispatch = useAppDispatch()
  const kept = useAppSelector((s) => s.drafts.clientUpdates)
  const [fault, setFault] = useState<TextKey | null>(null)
  const [copied, setCopied] = useState(false)
  const save = useSaveClientUpdates()
  const check = useCheckClientUpdates()
  const sync = useReleaseSync()
  const syncDisabled = !may || kept !== null || save.isPending
  const saved = draftOf(settings)
  const switching = useIsMutating({ mutationKey: ["power", "updates"] }) > 0
  const draft = kept ? { ...kept, isEnabled: saved.isEnabled } : saved
  const owned = draft.source === own
  const vpn = useEmbedded()("amnezia") && holds(user, scopes.readState)
  const configs = useConfigs(vpn).data ?? []
  const port = draft.port > 0 ? draft.port : settings.panelPort
  const socket =
    draft.isEnabled && owned ? socketFault(t, vpn ? configs : [], port === settings.panelPort ? null : port, draft.path) : ""
  const sameService = saved.source === address && saved.address.replace(/\/+$/, "") === draft.address.replace(/\/+$/, "")
  const tokenMissing = !owned && !sameService && draft.token.length === 0
  const refused = fault ?? (kept === null && settings.fault.length > 0 ? reason(settings.fault) : null)
  const live = kept === null && settings.isEnabled
  const problem = refused === "error.updatesDirectory" ? "clientUpdates.storageAdmin"
    : refused === "error.updatesFailed" ? "clientUpdates.startAdmin" : null

  function set(change: Partial<ClientUpdateDraft>) {
    const next = { ...draft, ...change }
    dispatch(clientUpdatesDrafted(same(next, saved) ? null : next))
    setCopied(false)
  }

  function updateSource(index: number, change: Partial<ClientUpdateSource>) {
    set({ additionalSources: draft.additionalSources.map((source, i) => i === index ? { ...source, ...change } : source) })
  }

  // Takes the source and the token that goes with it: the token of a store of the panel is not handed to a service.
  function pickSource(source: string) {
    if (source === saved.source) {
      set({ source, token: saved.token })
      return
    }

    set({ source, token: "" })
  }

  async function keep() {
    setFault(null)
    try {
      await save.mutateAsync(draft)
      dispatch(clientUpdatesDrafted(null))
    } catch (error) {
      setFault(complaint(error))
    }
  }

  const { prompt } = useEditorExit(may && (kept !== null), save.isPending, drop)

  function drop() {
    setFault(null)
    dispatch(clientUpdatesDrafted(null))
  }

  async function copy() {
    setCopied(await copyText(draft.token))
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      {prompt}
      <Part title={t("clientUpdates.partServing")}>
        <div className="sm:col-span-2">
          <div className={label}>{t("clientUpdates.source")}</div>
          <div className="mt-1.5 flex flex-wrap gap-5">
            {[own, address].map((one) => (
              <label key={one} className="flex items-center gap-2 text-sm text-ink" htmlFor={`client-updates-source-${one}`}>
                <input
                  id={`client-updates-source-${one}`}
                  type="radio"
                  name="client-updates-source"
                  checked={draft.source === one}
                  onChange={() => pickSource(one)}
                  className="size-4 accent-brand"
                />
                {t(one === own ? "clientUpdates.own" : "clientUpdates.address")}
              </label>
            ))}
          </div>
        </div>
      </Part>

      {owned ? (
        <Part title={t("clientUpdates.own")}>
          <div className="sm:col-span-2">
            <Line
              id="client-updates-directory"
              caption={t("clientUpdates.directory")}
              value={draft.directory}
              placeholder={settings.defaultDirectory}
              onChange={(directory) => set({ directory })}
            />
            {live && settings.status && !problem && <ReleaseStorage status={settings.status} />}
          </div>

          <Count
            id="client-updates-port"
            caption={t("settings.port")}
            value={draft.port}
            unset={String(settings.panelPort)}
            onChange={(value) => set({ port: value })}
          />

          <Line
            id="client-updates-path"
            caption={t("clientUpdates.path")}
            value={draft.path}
            onChange={(path) => set({ path })}
            fault={socket}
            after={<Regenerate title={t("clientUpdates.newPath")} onClick={() => set({ path: randomId() })} />}
          />

          <div className="sm:col-span-2">
            <label className={label} htmlFor="client-updates-token">
              {t("clientUpdates.token")}
            </label>
            <div className="mt-1 flex gap-2">
              <input
                id="client-updates-token"
                value={masked(draft.token)}
                readOnly
                className="min-w-0 flex-1 rounded-lg border border-line-input bg-input px-3 py-2.25 font-mono text-sm text-ink outline-none"
              />
              <button type="button" className={secondary} disabled={draft.token.length === 0} onClick={() => void copy()}>
                {copied ? t("clientUpdates.copied") : t("clientUpdates.copy")}
              </button>
              <Regenerate title={t("clientUpdates.newToken")} onClick={() => set({ token: freshToken() })} />
            </div>
          </div>

          <DownloadToken sync={sync} disabled={syncDisabled} />

          {draft.path.length > 0 && (
            <Shown id="client-updates-url" caption={t("clientUpdates.url")} value={urlOf(port, draft.path)} disabled={draft.linkedOnly} wide />
          )}

          <div className="flex flex-wrap gap-4 sm:col-span-2">
            <Flag
              id="client-updates-linked-only"
              caption={t("clientUpdates.linkedOnly")}
              value={draft.linkedOnly}
              onChange={(linkedOnly) => set({ linkedOnly })}
            />
            <Flag
              id="client-updates-default"
              disabled={draft.linkedOnly}
              caption={t("clientUpdates.default")}
              value={draft.default}
              onChange={(value) => set({ default: value })}
            />
          </div>
        </Part>
      ) : (
        <Part title={t("clientUpdates.address")}>
          <Line
            id="client-updates-address"
            caption={t("clientUpdates.serviceAddress")}
            value={draft.address}
            placeholder="https://updates.example.net/"
            onChange={(value) => set({ address: value.trim(), token: "" })}
            wide
          />

          <Line
            id="client-updates-service-token"
            caption={t("clientUpdates.token")}
            value={draft.token}
            password
            placeholder={sameService ? "••••••••" : ""}
            onChange={(token) => set({ token: token.trim() })}
            fault={tokenMissing ? t("clientUpdates.tokenNeeded") : ""}
          />

          <div className="flex flex-wrap items-end gap-3 pb-0.5">
            <button
              type="button"
              className={secondary}
              disabled={!may || !live || settings.source !== address || check.isPending}
              onClick={() => check.mutate()}
            >
              {check.isPending ? t("clientUpdates.checking") : t("clientUpdates.check")}
            </button>
            {live && settings.source === address && (check.isError
              ? <div role="alert" className="text-sm text-alarm"><RequestProblem error={check.error} /></div>
              : <ServiceLine settings={settings} checking={check.isPending || save.isPending} />)}
          </div>

          <div className="sm:col-span-2">
            <Flag
              id="client-updates-default"
              caption={t("clientUpdates.default")}
              value={draft.default}
              onChange={(value) => set({ default: value })}
            />
          </div>
        </Part>
      )}

      <SyncSettings sync={sync} disabled={syncDisabled} />

      <Part title={t("clientUpdates.additionalSources")}>
        <fieldset disabled={owned && draft.linkedOnly} className="flex min-w-0 flex-col gap-3 sm:col-span-2">
          {draft.additionalSources.map((source, index) => (
            <div key={index} className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
              <Line
                id={`client-updates-extra-url-${index}`}
                caption={t("clientUpdates.serviceAddress")}
                placeholder="https://updates.example.net/"
                value={source.url}
                onChange={(url) => updateSource(index, { url })}
              />
              <Line
                id={`client-updates-extra-pin-${index}`}
                caption={t("clientUpdates.sourcePin")}
                value={source.pin}
                onChange={(pin) => updateSource(index, { pin })}
              />
              <button
                type="button"
                className={tool}
                disabled={!may || save.isPending}
                onClick={() => set({ additionalSources: draft.additionalSources.filter((_, i) => i !== index) })}
              >
                {t("clientUpdates.removeSource")}
              </button>
            </div>
          ))}
          <button
            type="button"
            className={`${tool} self-start`}
            disabled={!may || save.isPending || draft.additionalSources.length >= 16}
            onClick={() => set({ additionalSources: [...draft.additionalSources, { url: "", pin: "" }] })}
          >
            {t("clientUpdates.addSource")}
          </button>
        </fieldset>
      </Part>

      {refused !== null && (
        <div role="alert" className="text-sm text-alarm">
          <ValidationMessage>{t(refused)}</ValidationMessage>
          {problem && <AdminDetails text={t(problem)} />}
        </div>
      )}

      {settings.isEnabled && (
        <div className="mt-5">
          <ReleaseList may={may} />
        </div>
      )}

      <FormFooter>
        <button type="button" className={secondary} disabled={kept === null || save.isPending} onClick={drop}>
          {t("settings.cancel")}
        </button>
        <button
          type="button"
          className={primary}
          disabled={!may || switching || kept === null || save.isPending || socket.length > 0 || tokenMissing}
          onClick={() => void keep()}
        >
          {t("settings.save")}
        </button>
      </FormFooter>
    </div>
  )
}

// Whether the service apart answered when it was last asked, and what it holds.
function ServiceLine({ settings, checking }: { settings: Settings; checking: boolean }) {
  const t = useText()
  if (settings.addressFault.length > 0) {
    const denied = settings.addressFault === "the service did not take the token"
    return (
      <div role="alert" className="min-w-0 pb-2 text-sm text-alarm">
        <ValidationMessage>{t(denied ? "clientUpdates.denied" : "clientUpdates.silent")}</ValidationMessage> {checking && <CheckSpinner />}
        {!denied && <AdminDetails text={t("clientUpdates.remoteAdmin")} />}
      </div>
    )
  }

  if (settings.status === null) {
    return null
  }

  if (!settings.status.writable) {
    return <ReleaseStorage status={settings.status} />
  }

  return (
    <span className="pb-2 text-sm text-muted">
      <span className="text-good">✓</span>
      {` ${t("clientUpdates.answers", { count: settings.status.releases, size: bytes(t, settings.status.bytes) })}`}
    </span>
  )
}

function masked(token: string): string {
  return token.length > 8 ? `${token.slice(0, 4)}…${token.slice(-2)}` : token
}

// The address the clients read the releases at through the host the panel is open on.
function urlOf(port: number, path: string): string {
  const host = window.location.hostname
  const named = host.includes(":") ? `[${host}]` : host

  return `https://${named}:${port}/${path.replace(/^\/+|\/+$/g, "")}/`
}
