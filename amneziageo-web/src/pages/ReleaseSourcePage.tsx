import { useState } from "react"
import { Link, useNavigate, useParams } from "react-router-dom"
import { releasePage } from "@/api/clientUpdates"
import type { ReleaseSource } from "@/api/releaseSync"
import { useReleaseSync } from "@/api/releaseSync"
import { Dialog } from "@/components/Dialog"
import { useEditorExit } from "@/components/EditorExit"
import { FormFooter } from "@/components/FormFooter"
import { Flag, Line, Shown, Switch } from "@/components/fields"
import { AccessToken } from "@/components/ReleaseToken"
import { SourceActions, SourceProblem } from "@/components/ReleaseSync"
import type { SourceProps } from "@/components/releaseSyncState"
import { syncTime } from "@/components/releaseSourceIssue"
import { direction, editSourceUrl, sourceChange, sourceState, sourcePreference, sourceTitle, sourceUrl } from "@/components/releaseSyncState"
import { RequestProblem } from "@/components/RequestProblem"
import { card, chip, danger, label, primary, secondary, toolRisky } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"

export function ReleaseSourcePage() {
  const t = useText()
  const { sourceId } = useParams()
  const sync = useReleaseSync()
  const { data, error, isPending } = sync.status
  const item = data?.items?.find(source => source.id === sourceId)

  return <div className="@container mt-4 flex min-w-0 flex-col gap-3.5">
    <Link to={releasePage()} className="self-start text-sm text-brand-ink hover:underline">← {t("federation.back")}</Link>
    {error && <div role="alert" className="text-sm text-alarm"><RequestProblem error={error} /></div>}
    {data && item ? <SourceEditor key={item.id} status={data} item={item} sync={sync} disabled={!!error} />
      : !error && <div className="text-sm text-muted">{t(isPending ? "page.loading" : "clientUpdates.sourceChanged")}</div>}
  </div>
}

function SourceEditor(props: SourceProps) {
  const t = useText()
  const language = useLanguage()
  const navigate = useNavigate()
  const { status, item, sync } = props
  const { change } = sync
  const view = sourceState(props)
  const linked = item.kind === "linked"
  const original = linked ? undefined : status.github.find(one => one.url === item.url)
  const [modified, setModified] = useState<ReleaseSource | null>(null)
  const [confirm, setConfirm] = useState(false)
  const draft = modified ?? original
  const dirty = !!draft && !!original && (draft.url !== original.url || draft.stable !== original.stable
    || draft.beta !== original.beta || draft.token !== undefined)
  const result = draft && sourceChange(status, item.url, draft)
  const name = sourceTitle(item)
  const type = linked ? t("routing.linkedServer") : item.kind === "server" ? t("clientUpdates.updateServer") : "GitHub Releases"
  const github = original && original.kind !== "server" ? sourceUrl(original) : null
  const { prompt, leave } = useEditorExit(dirty, change.isPending && !view.running)
  const back = () => leave(() => navigate(releasePage(), { replace: true }))
  const fault = result?.error
  const save = () => {
    if (!result?.action || !dirty || !view.mayConfigure) return
    change.mutate({ ...result.action, target: item.id }, { onSuccess: back })
  }
  const remove = () => {
    if (!view.mayConfigure) return
    change.mutate(sourcePreference(status, item, { remove: true }), { onSuccess: back, onError: () => setConfirm(false) })
  }
  const hint = !item.enabled ? t("sync.disabled") : !item.receive ? t("sync.sendOnly") : view.running ? t("clientUpdates.syncRunning") : ""
  const summary = view.running ? t("sync.checking")
    : view.error ? syncTime(item.lastAttempt, language)
    : item.cancelled ? t("clientUpdates.syncCancelled")
    : !view.last ? "—" : view.last.downloaded > 0
      ? t("clientUpdates.syncResult", { downloaded: view.last.downloaded, skipped: view.last.skipped }) : t("sync.current")

  return <>
    {prompt}
    <h2 className="text-xl font-semibold wrap-anywhere">{name}</h2>
    <div className={`flex min-w-0 flex-col gap-3.5 p-4.5 ${card}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-2">
          <h3 className="text-sm font-semibold text-ink-soft">{type}</h3>
          <span className={chip}>{direction(t, item)}</span>
        </div>
        <Switch id="release-enabled" value={item.enabled} caption={t("proxies.on")} disabled={!view.mayConfigure || dirty}
          onChange={enabled => change.mutate(sourcePreference(status, item, { enabled }))} />
      </div>
      {linked ? <Shown id="release-server" caption={t("clientUpdates.serviceAddress")} value={item.url} /> : draft && original &&
        <fieldset disabled={!view.mayConfigure} className="flex min-w-0 flex-col gap-3.5">
          <Line id="release-repository" caption={t(item.kind === "server" ? "clientUpdates.serviceAddress" : "clientUpdates.repository")}
            captionAction={github && <a className="ml-auto text-xs text-brand-ink hover:underline"
              target="_blank" rel="noreferrer" href={github}>{t("sync.openGitHub")} ↗</a>}
            value={draft.url} onChange={(url) => setModified(editSourceUrl(draft, url))}
            fault={fault && fault !== "clientUpdates.channelRequired" && fault !== "clientUpdates.invalidAccessToken" ? t(fault) : ""} />
          <div className="grid gap-3.5 @min-[520px]:grid-cols-2">
            <AccessToken saved={!!original.hasToken && sourceUrl(draft) === sourceUrl(original)}
              value={draft.token} onChange={(token) => setModified({ ...draft, token })} />
            <fieldset>
              <legend className={label}>{t("clientUpdates.channels")}</legend>
              <div className="mt-1 flex min-h-10 flex-wrap items-center gap-5">
                <Flag id="release-stable" caption="Stable" value={draft.stable} onChange={(stable) => setModified({ ...draft, stable })} />
                <Flag id="release-beta" caption="Beta" value={draft.beta} onChange={(beta) => setModified({ ...draft, beta })} />
              </div>
            </fieldset>
          </div>
        </fieldset>}
    </div>
    <div className={`flex min-w-0 flex-col gap-3.5 p-4.5 ${card}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="text-sm font-semibold text-ink-soft">{t("federation.sync")}</h3>
        <span className={label}>{hint}</span>
      </div>
      <SourceActions {...props} dirty={dirty} />
      <dl className="grid gap-3 border-t border-line pt-3 text-sm tabular-nums @min-[520px]:grid-cols-2">
        <div>
          <dt className={label}>{t("federation.lastSuccess")}</dt>
          <dd>{syncTime(item.lastSuccess, language)}</dd>
        </div>
        <div>
          <dt className={label}>{t(view.error ? "sync.attempt" : "federation.result")}</dt>
          <dd aria-live="polite" className={view.error ? "text-alarm" : view.last ? "text-good" : ""}>{summary}</dd>
        </div>
      </dl>
      <SourceProblem {...props} />
    </div>
    <FormFooter word={fault} error={view.mutationError}>
      <div className="grid w-full auto-rows-fr grid-cols-2 gap-2 @min-[520px]:grid-cols-[116px_1fr_116px_116px]">
        <button type="button" className={`${toolRisky} col-span-2 row-start-2 h-10! justify-center @min-[520px]:col-span-1 @min-[520px]:row-start-1`}
          disabled={!view.mayConfigure} onClick={() => setConfirm(true)}>{t("action.delete")}</button>
        <button type="button" className={`${secondary} @min-[520px]:col-start-3`} disabled={!dirty || !view.mayConfigure}
          onClick={() => { change.reset(); setModified(null) }}>{t("action.cancel")}</button>
        <button type="button" className={primary} disabled={!dirty || !result?.action || !view.mayConfigure}
          onClick={save}>{t("settings.save")}</button>
      </div>
    </FormFooter>
    {confirm && <Dialog title={t("sync.delete", { name })} onClose={() => { if (!change.isPending) setConfirm(false) }} actions={
      <div className="grid w-full auto-rows-fr gap-2 min-[480px]:grid-cols-2">
        <button type="button" className={secondary} disabled={change.isPending} onClick={() => setConfirm(false)}>{t("action.cancel")}</button>
        <button type="button" className={danger} disabled={!view.mayConfigure} onClick={remove}>{t("action.delete")}</button>
      </div>
    }>{t(linked ? "sync.removeLinked" : "sync.keepReleases")}</Dialog>}
  </>
}
