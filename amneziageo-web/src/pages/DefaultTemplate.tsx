import { RequestProblem } from "@/components/RequestProblem"
import { useState } from "react"
import { useNavigate } from "react-router-dom"
import { scopes } from "@/api/scopes"
import { draftOf, useChangeDefaultTemplate, useDefaultTemplate, useRefreshDefaultTemplate, useResetDefaultTemplate } from "@/api/templates"
import { Dialog } from "@/components/Dialog"
import { TemplateForm } from "@/components/TemplateForm"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import { primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { useSpot } from "@/store/spots"

export function DefaultTemplate() {
  const t = useText()
  const navigate = useNavigate()
  const defaults = useDefaultTemplate()
  const change = useChangeDefaultTemplate()
  const reset = useResetDefaultTemplate()
  const refresh = useRefreshDefaultTemplate()
  const back = useSpot("/clients/templates")
  const may = holds(useAppSelector((s) => s.auth.user), scopes.manageClients)
  const [confirmReset, setConfirmReset] = useState(false)
  const [revision, restart] = useEditorRevision()
  const held = defaults.data

  useTail([{ label: t("clients.noTemplate") }])

  if (held === undefined) {
    return <div className="mt-4 text-sm text-muted">{defaults.error === null ? t("templates.loading") : <RequestProblem error={defaults.error} />}</div>
  }

  return (
    <div>
      <TemplateForm
        key={revision}
        start={draftOf(held)}
        held={held}
        fixedName
        readOnly={!may}
        activity={change.isPending ? "save" : reset.isPending ? "reset" : refresh.isPending ? "refresh" : undefined}
        error={change.error ?? reset.error ?? refresh.error}
        onSave={(draft) => void change.mutateAsync(draft).then(restart).catch(() => undefined)}
        onCancel={() => { change.reset(); reset.reset(); refresh.reset(); restart() }}
        onClose={() => navigate(back)}
        onReset={() => setConfirmReset(true)}
        onRefresh={may && held.entries.length > 0 ? () => refresh.mutate() : undefined}
      />
      {confirmReset && (
        <Dialog
          title={t("templates.resetConfirm")}
          onClose={() => { if (!reset.isPending) { setConfirmReset(false) } }}
          actions={<>
            <button type="button" onClick={() => setConfirmReset(false)} disabled={reset.isPending} className={secondary}>{t("templates.cancel")}</button>
            <button type="button" onClick={() => {
              setConfirmReset(false)
              void reset.mutateAsync().then(restart).catch(() => undefined)
            }} className={primary}>{t("templates.reset")}</button>
          </>}
        >
          {reset.error !== null && <div className="text-alarm"><RequestProblem error={reset.error} /></div>}
        </Dialog>
      )}
    </div>
  )
}
