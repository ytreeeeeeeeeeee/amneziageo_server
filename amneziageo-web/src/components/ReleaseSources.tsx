import { useState } from "react"
import { complaintCode } from "@/api/auth"
import type { ReleasePreset, ReleaseSource, SyncStatus, useReleaseSync } from "@/api/releaseSync"
import { Dialog } from "@/components/Dialog"
import { Flag, Line, Pick } from "@/components/fields"
import { FieldError } from "@/components/FormValidation"
import { canAddDefault, defaultRepository, editSourceUrl, maxRepositories, presetChanged, sourceChange, sourceUrl, switchSource, validToken } from "@/components/releaseSyncState"
import { AccessToken } from "@/components/ReleaseToken"
import { RequestProblem } from "@/components/RequestProblem"
import { chip, label, primary, secondary, tool } from "@/components/styles"
import { useText } from "@/i18n"

type Edit = { kind: "add" } | { kind: "defaults"; preset: ReleasePreset; available: boolean }
type Sync = ReturnType<typeof useReleaseSync>
type Props = { status: SyncStatus; disabled: boolean; change: Sync["change"]; refresh: Sync["status"]["refetch"] }

function SourceLink({ source }: { source: ReleaseSource }) {
  const url = sourceUrl(source)
  return url && (
    <a className="min-w-0 wrap-anywhere text-sm text-brand-ink hover:underline" href={url} target="_blank" rel="noreferrer">
      {url}
    </a>
  )
}

export function ReleaseSources({ status, disabled, change, refresh }: Props) {
  const t = useText()
  const [edit, setEdit] = useState<Edit | null>(null)
  const [loading, setLoading] = useState(false)

  function open(next: Edit | null) {
    change.reset()
    setEdit(next)
  }

  async function add(defaults: boolean) {
    setLoading(true)
    const result = await refresh()
    setLoading(false)
    const current = result.data
    if (result.isError || !current || current.running || current.github.length >= maxRepositories) {
      return
    }
    if (!defaults) {
      open({ kind: "add" })
    } else if (current.preset && canAddDefault(current)) {
      open({ kind: "defaults", preset: current.preset, available: current.available })
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-2">
      <span className="mr-auto text-sm font-medium text-ink">{t("clientUpdates.releaseSources")}</span>
      <button type="button" className={tool} disabled={disabled || loading || status.github.length >= maxRepositories}
        aria-busy={loading} onClick={() => void add(false)}>{t("action.add")}</button>
      {edit && <SourceDialog key={edit.kind} status={status} disabled={disabled || loading} change={change}
        edit={edit} close={() => { if (!loading) open(null) }} defaults={() => void add(true)} />}
    </div>
  )
}

type EditorProps = Omit<Props, "refresh"> & { edit: Edit; close: () => void; defaults: () => void }

function SourceDialog({ status, disabled, change, edit, close, defaults }: EditorProps) {
  const t = useText()
  const preset = edit.kind === "defaults" ? edit.preset : undefined
  const [draft, setDraft] = useState<ReleaseSource>(preset?.source ?? { url: "", stable: true, beta: false, automatic: false })
  const editing = edit.kind === "add"
  const server = draft.kind === "server"
  const offerDefault = edit.kind === "add" && canAddDefault(status)
  const title = edit.kind === "defaults" ? t(edit.available ? "clientUpdates.useDefault" : "clientUpdates.enableDefault")
    : t("clientUpdates.newRepository")
  const result = sourceChange(status, undefined, draft)
  const failure = "error" in result ? result.error : null
  const action = preset ? { preset: { ...preset, source: draft } } : result.action
  const stale = preset && (presetChanged(status, preset) || complaintCode(change.error) === "updates-preset-changed")
  const blocked = disabled || stale || !!failure || !action
  const cancel = () => { if (!change.isPending) close() }

  function apply() {
    if (!blocked && action) {
      change.mutate(action, { onSuccess: close })
    }
  }

  return (
    <Dialog title={title} onClose={cancel} actions={
      <div className="grid w-full auto-rows-fr gap-2 min-[480px]:grid-cols-2">
        <button type="button" className={secondary} disabled={change.isPending} onClick={cancel}>{t("action.cancel")}</button>
        <button type="button" className={primary} disabled={blocked}
          onClick={apply} aria-busy={change.isPending}>
          {change.isPending && <span className="mr-2 inline-block size-3 animate-spin rounded-full border-2 border-current border-r-transparent" />}
          {change.isPending ? t("clientUpdates.saving") : editing ? t("action.add") : t("action.confirm")}
        </button>
      </div>
    }>
      <fieldset className="flex max-h-[60dvh] min-w-0 flex-col gap-3 overflow-y-auto" disabled={disabled || stale}>
        {editing && <>
          <Pick id="release-kind" caption={t("clientUpdates.sourceKind")} value={draft.kind ?? "github"}
            onChange={(kind) => setDraft({ ...switchSource(draft, kind), automatic: false })}>
            <option value="github">GitHub Releases</option>
            <option value="server">{t("clientUpdates.updateServer")}</option>
          </Pick>
          <Line id="release-repository" caption={t(server ? "clientUpdates.serviceAddress" : "clientUpdates.repository")}
            captionAction={offerDefault && <button type="button" className="ml-auto text-xs text-brand-ink hover:underline"
              onClick={defaults}>{t("clientUpdates.defaultServer")}</button>}
            placeholder={server ? "https://updates.example.net/" : status.preset?.source.url ?? defaultRepository}
            value={draft.url} onChange={(url) => setDraft(editSourceUrl(draft, url))}
            fault={draft.url && failure && failure !== "clientUpdates.channelRequired" && failure !== "clientUpdates.invalidAccessToken" ? t(failure) : ""} />
          <div>
            <div className={label}>{t("clientUpdates.channels")}</div>
            <div className="mt-1 flex flex-wrap gap-5">
              <Flag id="release-stable" caption="Stable" value={draft.stable} onChange={(stable) => setDraft({ ...draft, stable })} />
              <Flag id="release-beta" caption="Beta" value={draft.beta} onChange={(beta) => setDraft({ ...draft, beta })} />
            </div>
          </div>
        </>}
        {preset && <div className="space-y-2">
          <SourceLink source={preset.source} />
          <div className="flex flex-wrap gap-2">
            {preset.source.stable && <span className={chip}>Stable</span>}
            {preset.source.beta && <span className={chip}>Beta</span>}
            <span className={chip}>{t(preset.automatic ? "clientUpdates.autoMode" : "clientUpdates.manualMode")}</span>
          </div>
        </div>}
        <AccessToken saved={false} value={draft.token} onChange={(token) => setDraft({ ...draft, token })} />
        {failure && (!editing || failure === "clientUpdates.channelRequired") && validToken(draft.token) && <FieldError>{t(failure)}</FieldError>}
        {stale ? <FieldError>{t("error.presetChanged")}</FieldError>
          : change.error && <div role="alert" className="text-alarm"><RequestProblem error={change.error} /></div>}
      </fieldset>
    </Dialog>
  )
}
