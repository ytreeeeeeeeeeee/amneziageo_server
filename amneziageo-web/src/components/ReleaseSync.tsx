import { useId, useState } from "react"
import { Link } from "react-router-dom"
import { releasePage } from "@/api/clientUpdates"
import type { Sync } from "@/api/releaseSync"
import { AdminDetails } from "@/components/AdminDetails"
import { Part, Switch } from "@/components/fields"
import { Glyph } from "@/components/Glyph"
import { ReleaseSources } from "@/components/ReleaseSources"
import { RequestProblem } from "@/components/RequestProblem"
import { issueDetails, syncTime } from "@/components/releaseSourceIssue"
import { direction, sourcePreference, sourceState, sourceTitle } from "@/components/releaseSyncState"
import { chip, label, tool } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import type { SourceProps } from "@/components/releaseSyncState"

export function SyncSettings({ disabled, sync }: { disabled: boolean; sync: Sync }) {
  const t = useText()
  const { status, change } = sync
  const current = status.data
  const blocked = disabled || status.isError || !!current?.running || change.isPending || sync.cancel.isPending
  const preference = change.variables && "linkedOnly" in change.variables
  const error = status.error ?? (preference ? change.error : null)
  return (
    <Part title={t("clientUpdates.syncTitle")}>
      {status.isPending && <div className="text-sm text-muted">{t("page.loading")}</div>}
      {current && <div className="@container flex min-w-0 flex-col gap-3.5 sm:col-span-2">
        <ReleaseSources status={current} disabled={blocked} change={change} refresh={status.refetch} />
        {current.items?.map(item => <SourceRow key={item.id} status={current} item={item} sync={sync} disabled={disabled} />)}
        {!current.items?.length && <span className={label}>{t("clientUpdates.syncNone")}</span>}
      </div>}
      {error && <div role="alert" className="flex flex-wrap items-center gap-3 text-sm text-alarm sm:col-span-2">
        <RequestProblem error={error} />
        {status.isError && <button type="button" className={tool} disabled={status.isFetching}
          onClick={() => void status.refetch()}>{t("diagnostics.refresh")}</button>}
      </div>}
    </Part>
  )
}

function SourceRow(props: SourceProps) {
  const t = useText()
  const language = useLanguage()
  const { status, item } = props
  const view = sourceState(props)
  const id = useId()
  const [expanded, setExpanded] = useState<string | null>(null)
  const name = sourceTitle(item)
  const target = releasePage("sources/" + encodeURIComponent(item.id))
  const source = status.github.find(one => one.url === item.url)
  const channels = [source?.stable && "Stable", source?.beta && "Beta"].filter(Boolean).join(" · ")
  const issue = view.error && [view.error, item.lastAttempt].join("/")
  const showing = !!issue && expanded === issue
  const summary = !item.enabled ? t("proxies.off") : view.running ? t("clientUpdates.syncRunning")
    : item.cancelled ? t("sync.cancelled") : item.lastSuccess ? syncTime(item.lastSuccess, language) : ""

  return <section aria-label={name} className="grid min-w-0 items-center gap-x-3 gap-y-2.5 border-t border-line pt-3.5 @min-[780px]:grid-cols-[minmax(0,1fr)_auto]">
    <div className="flex min-w-0 flex-wrap items-center justify-between gap-x-3 gap-y-1 @min-[780px]:grid">
      <div className="flex min-w-0 items-center gap-1">
        <Link to={target} className="min-w-0 text-sm font-medium wrap-anywhere text-brand-ink hover:underline">{name}</Link>
        {issue && <button type="button" aria-expanded={showing} aria-controls={id}
          aria-label={t(showing ? "sync.hideError" : "sync.showError", { name })}
          className="grid size-7 shrink-0 place-items-center rounded-lg text-alarm hover:bg-alarm-soft aria-expanded:bg-alarm-soft"
          onClick={() => setExpanded(showing ? null : issue)}>
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" aria-hidden>
            <circle cx="12" cy="12" r="9.4"/><path d="M12 7v6m0 3.3v.2"/>
          </svg>
        </button>}
      </div>
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted">
        <span>{direction(t, item)}</span>
        {channels && <span className={chip}>{channels}</span>}
        <span aria-live="polite">{summary}</span>
      </div>
    </div>
    <SourceActions {...props} gear={<Link to={target} aria-label={t("action.settings") + " " + name}
      className="grid size-8 shrink-0 place-items-center rounded-lg bg-canvas text-muted hover:bg-active hover:text-ink">
      <Glyph name="gear" className="size-4.5" />
    </Link>} />
    <div id={id} className="col-span-full min-w-0" hidden={!showing}>
      {showing && <SourceProblem {...props} hide={() => setExpanded(null)} />}
    </div>
    {view.mutationError && <div role="alert" className="col-span-full text-sm text-alarm"><RequestProblem error={view.mutationError} /></div>}
  </section>
}

export function SourceProblem(props: SourceProps & { hide?: () => void }) {
  const t = useText()
  const language = useLanguage()
  const { item, hide } = props
  const { error } = sourceState(props)
  if (!error) return null
  const report = issueDetails(t, language, item, sourceTitle(item), error)
  return <div className="min-w-0 text-[13px] wrap-anywhere" aria-live="polite">
    <p className="text-alarm">{report.text}</p>
    <AdminDetails text={report.details} afterCopy={hide &&
      <button type="button" className="ml-4 text-xs text-brand-ink hover:underline" onClick={hide}>⌃ {t("update.hide")}</button>} />
  </div>
}

export function SourceActions(props: SourceProps & { dirty?: boolean; gear?: React.ReactNode }) {
  const t = useText()
  const id = useId()
  const view = sourceState(props)
  const { item, sync, status, dirty, gear } = props
  const { change, cancel } = sync

  return <div className={`grid grid-cols-[1fr_auto] items-center gap-2.5 @min-[510px]:flex ${gear ? "justify-end" : "justify-between"}`}>
    <div className={gear ? "@max-[779px]:mr-auto" : ""}>
      <Switch id={id} caption={t("sync.automatic")} value={item.automatic}
        disabled={!view.mayRun || !!dirty}
        onChange={(automatic) => change.mutate(sourcePreference(status, item, { automatic }))} />
    </div>
    <button type="button" className={`${tool} col-span-full row-start-2 justify-center @min-[510px]:w-42`}
      disabled={(!view.mayRun || dirty) && !view.mayCancel} aria-busy={view.running}
      onClick={() => {
        if (view.mayCancel) {
          cancel.mutate(item.id)
        } else {
          cancel.reset()
          change.mutate({ run: item.id })
        }
      }}>
      <Glyph name="refresh" className={`size-4 ${view.running ? "motion-safe:animate-spin" : ""}`} />
      {t(view.cancelling ? "clientUpdates.syncCancelling" : view.mayCancel ? "sync.cancel"
        : view.running ? "clientUpdates.syncRunning" : "clientUpdates.syncNow")}
    </button>
    {gear}
  </div>
}
