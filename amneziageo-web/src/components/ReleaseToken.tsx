import { useState } from "react"
import type { useReleaseSync } from "@/api/releaseSync"
import { Dialog } from "@/components/Dialog"
import { Help } from "@/components/fields"
import { FieldError } from "@/components/FormValidation"
import { validToken } from "@/components/releaseSyncState"
import { RequestProblem } from "@/components/RequestProblem"
import { field, label, primary, secondary, tool } from "@/components/styles"
import { useText } from "@/i18n"

interface TokenProps {
  value?: string
  saved: boolean
  onChange: (value?: string) => void
}

export function AccessToken({ value, saved, onChange }: TokenProps) {
  const t = useText()
  const invalid = !validToken(value)

  return (
    <div>
      <div className="flex flex-wrap items-center justify-between gap-1">
        <label className={label} htmlFor="release-token">{t("clientUpdates.accessToken")}</label>
        {saved && !value && <button type="button" className="text-xs text-brand-ink hover:underline"
          onClick={() => onChange(value === "" ? undefined : "")}>
          {t(value === "" ? "clientUpdates.undoRemoveToken" : "clientUpdates.removeToken")}
        </button>}
      </div>
      <input id="release-token" type="password" autoComplete="new-password" spellCheck={false}
        className={`mt-1 ${field}`} value={value ?? ""} placeholder={saved && value === undefined ? "••••••••" : ""}
        onChange={(event) => onChange(event.target.value || undefined)}
        aria-invalid={invalid || undefined} aria-describedby={invalid ? "release-token-error" : undefined} />
      {invalid && <FieldError id="release-token-error">{t("clientUpdates.invalidAccessToken")}</FieldError>}
    </div>
  )
}

export function DownloadToken({ sync, disabled }: { sync: ReturnType<typeof useReleaseSync>; disabled: boolean }) {
  const t = useText()
  const [open, setOpen] = useState(false)
  const [value, setValue] = useState<string>()
  const { status, change } = sync
  const current = status.data
  if (!current?.available) {
    return null
  }
  const blocked = disabled || status.isError || current.running || change.isPending || sync.cancel.isPending
  const saved = !!current.hasDownloadToken

  function toggle(show: boolean) {
    if (!change.isPending || !show) {
      change.reset()
      setValue(undefined)
      setOpen(show)
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-1 sm:col-span-2">
      <button type="button" className={tool} disabled={blocked} onClick={() => toggle(true)}>
        {t("clientUpdates.downloadToken")}{saved && <span className="text-good">✓</span>}
      </button>
      <Help text={t("clientUpdates.downloadTokenHint")} />
      {open && <Dialog title={t("clientUpdates.downloadToken")} onClose={() => { if (!change.isPending) toggle(false) }} actions={
        <div className="grid w-full auto-rows-fr gap-2 min-[480px]:grid-cols-2">
          <button type="button" className={secondary} disabled={change.isPending} onClick={() => toggle(false)}>{t("action.cancel")}</button>
          <button type="button" className={primary} disabled={blocked || value === undefined || !validToken(value)}
            onClick={() => change.mutate({ automatic: current.automatic, downloadToken: value }, { onSuccess: () => toggle(false) })}>
            {t(change.isPending ? "clientUpdates.saving" : "settings.save")}
          </button>
        </div>
      }>
        <fieldset disabled={blocked}>
          <AccessToken saved={saved} value={value} onChange={setValue} />
        </fieldset>
        {change.error && <div role="alert" className="mt-2 text-alarm"><RequestProblem error={change.error} /></div>}
      </Dialog>}
    </div>
  )
}
