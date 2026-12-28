import { RequestProblem } from "@/components/RequestProblem"
import { useId, useState } from "react"
import { useFailure } from "@/api/failure"
import { busy, useDeleteUpdateBackup, useRollbackUpdateBackup, useUpdate, useUpdateBackups } from "@/api/update"
import type { UpdateBackup } from "@/api/update"
import { Dialog } from "@/components/Dialog"
import { card, danger, secondary, tool, toolRisky } from "@/components/styles"
import { bytes } from "@/format"
import { useLanguage, useText } from "@/i18n"
import { useAppDispatch } from "@/store/hooks"
import { updateWatched } from "@/store/uiSlice"

type Action = { kind: "rollback" | "delete"; backup: UpdateBackup }

export function UpdateBackupCard({ manage }: { manage: boolean }) {
  const t = useText()
  const language = useLanguage()
  const heading = useId()
  const dispatch = useAppDispatch()
  const list = useUpdateBackups()
  const update = useUpdate(manage)
  const rollback = useRollbackUpdateBackup()
  const remove = useDeleteUpdateBackup()
  const listError = useFailure(list)
  const error = rollback.error ?? remove.error ?? listError
  const [action, setAction] = useState<Action | null>(null)
  const waiting = rollback.isPending || remove.isPending
  const locked = waiting || list.data?.busy === true || busy(update.data)
  const unknown = t("update.backups.unknown")

  function creationTime(backup: UpdateBackup) {
    const date = backup.createdAt ?? backup.installedAt
    return date ? <time dateTime={date}>{new Date(date).toLocaleString(language)}</time> : unknown
  }

  function ask(kind: Action["kind"], backup: UpdateBackup) {
    rollback.reset()
    remove.reset()
    setAction({ kind, backup })
  }

  async function apply(action: Action) {
    setAction(null)
    if (action.kind === "delete") {
      remove.mutate(action.backup.id)
      return
    }

    try {
      const state = await rollback.mutateAsync(action.backup.id)
      const to = state.run?.to ?? action.backup.from
      if (to !== null) {
        dispatch(updateWatched({
          from: state.run?.from ?? state.current,
          to,
          started: Date.now(),
          runStarted: state.run?.started,
          rollback: true,
        }))
      }
    } catch {
      return
    }
  }

  return (
    <section aria-labelledby={heading} aria-busy={waiting} className={`p-4 ${card}`}>
      <h2 id={heading} className="text-sm font-medium text-ink">{t("update.backups.title")}</h2>

      {error && <p role="alert" className="mt-3 text-sm text-alarm"><RequestProblem error={error} /></p>}
      {waiting && (
        <p role="status" className="mt-3 text-sm text-muted">
          {t(rollback.isPending ? "update.backups.starting" : "update.backups.deleting")}
        </p>
      )}

      {list.data === undefined && listError === null && <p className="mt-3 text-sm text-muted">{t("page.loading")}</p>}
      {list.data?.items.length === 0 && <p className="mt-3 text-sm text-muted">{t("update.backups.empty")}</p>}

      {list.data && list.data.items.length > 0 && (
        <ul className="mt-3 divide-y divide-line border-t border-line">
          {list.data.items.map((backup) => (
            <li key={backup.id} className="flex flex-wrap items-center justify-between gap-3 py-3 last:pb-0">
              <dl className="grid min-w-0 grow grid-cols-[minmax(0,1fr)_auto] gap-3 sm:grid-cols-3">
                <div className="col-span-2 sm:col-span-1">
                  <dt className="text-xs text-muted">{t("update.backups.created")}</dt>
                  <dd className="mt-0.5 text-sm text-ink">{creationTime(backup)}</dd>
                </div>
                <div>
                  <dt className="text-xs text-muted">{t("update.backups.from")}</dt>
                  <dd className="mt-0.5 text-sm break-words text-ink">{backup.from ?? unknown}</dd>
                </div>
                <div>
                  <dt className="text-xs text-muted">{t("update.backups.size")}</dt>
                  <dd className="mt-0.5 text-sm text-ink">{bytes(t, backup.bytes)}</dd>
                </div>
              </dl>
              {manage && (
                <div className="ml-auto flex flex-wrap gap-2">
                  <button
                    type="button"
                    className={tool}
                    disabled={locked || !backup.canRollback || backup.from === null}
                    title={backup.canRollback ? undefined : t("error.updateBackupUnavailable")}
                    onClick={() => ask("rollback", backup)}
                  >
                    {t("update.backups.rollback")}
                  </button>
                  <button type="button" className={toolRisky} disabled={locked} onClick={() => ask("delete", backup)}>
                    {t("update.backups.delete")}
                  </button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      {action && manage && (
        <Dialog
          title={t(action.kind === "rollback" ? "update.backups.rollbackTitle" : "update.backups.deleteTitle")}
          onClose={() => setAction(null)}
          actions={
            <>
              <button type="button" className={secondary} onClick={() => setAction(null)}>{t("backup.cancel")}</button>
              <button type="button" className={danger} disabled={locked} onClick={() => void apply(action)}>
                {t(action.kind === "rollback" ? "update.backups.rollback" : "update.backups.delete")}
              </button>
            </>
          }
        >
          <p>
            {action.kind === "rollback"
              ? t("update.backups.confirmRollback", { version: action.backup.from ?? unknown })
              : action.backup.from === null
                ? t("update.backups.confirmDelete")
                : t("update.backups.confirmDeleteVersion", { version: action.backup.from })}
          </p>
        </Dialog>
      )}
    </section>
  )
}
