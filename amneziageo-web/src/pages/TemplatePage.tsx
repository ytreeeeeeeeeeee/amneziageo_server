import { TemplateRemove } from "@/pages/TemplateRemove"
import { Navigate, useNavigate, useParams } from "react-router-dom"
import {
  draftOf,
  freshTemplate,
  useAddTemplate,
  useChangeTemplate,
  useRefreshTemplate,
  useTemplates,
} from "@/api/templates"
import { TemplateForm } from "@/components/TemplateForm"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import { useText } from "@/i18n"
import { useSpot } from "@/store/spots"

export function TemplatePage() {
  const t = useText()
  const navigate = useNavigate()
  const { templateId } = useParams()
  const templates = useTemplates()
  const add = useAddTemplate()
  const [revision, restart] = useEditorRevision()
  const change = useChangeTemplate()
  const refresh = useRefreshTemplate()
  const held = templateId === undefined ? undefined : templates.data?.find((one) => one.id === Number(templateId))
  const back = useSpot("/clients/templates")

  useTail(held === undefined ? [{ label: t("templates.newTitle") }] : [{ label: held.name }])

  if (templateId === undefined) {
    return (
      <TemplateForm
        start={freshTemplate}
        activity={add.isPending ? "save" : undefined}
        error={add.error}
        key={`new:${revision}`}
        onSave={(draft, leave) => void add.mutateAsync(draft).then((made) => leave(() => navigate(`/clients/templates/${made.id}/edit`, { replace: true }))).catch(() => undefined)}
        onCancel={() => { add.reset(); restart() }}
        onClose={() => navigate(back)}
      />
    )
  }

  if (held === undefined) {
    return templates.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("templates.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  return (
    <div>
      <TemplateForm
        key={`${held.id}:${revision}`}
        start={draftOf(held)}
        held={held}
        activity={change.isPending ? "save" : refresh.isPending ? "refresh" : add.isPending ? "duplicate" : undefined}
        error={change.error ?? refresh.error ?? add.error}
        onSave={(draft) => void change.mutateAsync({ id: held.id, draft }).then(restart).catch(() => undefined)}
        onCancel={() => { change.reset(); refresh.reset(); add.reset(); restart() }}
        onClose={() => navigate(back)}
        removal={(controls) => <TemplateRemove {...controls} held={held} back={back} />}
        onRefresh={held.entries.length > 0 ? () => refresh.mutate(held.id) : undefined}
        onDuplicate={(leave) => void add
          .mutateAsync({ ...draftOf(held), name: t("templates.copyName", { name: held.name }), clients: [] })
          .then((made) => leave(() => navigate(`/clients/templates/${made.id}/edit`))).catch(() => undefined)}
      />
    </div>
  )
}
