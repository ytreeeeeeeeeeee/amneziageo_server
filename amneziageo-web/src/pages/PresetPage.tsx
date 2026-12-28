import { PresetRemove } from "@/pages/PresetRemove"
import { RequestProblem } from "@/components/RequestProblem"
import { Navigate, useNavigate, useParams } from "react-router-dom"
import { draftOf, freshPreset, useAddPreset, useChangePreset, usePresets } from "@/api/presets"
import { PresetForm } from "@/components/PresetForm"
import { HeadActions } from "@/components/Section"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import { secondary } from "@/components/styles"
import { useText } from "@/i18n"
import { useSpot } from "@/store/spots"

export function PresetPage() {
  const t = useText()
  const navigate = useNavigate()
  const { presetId } = useParams()
  const presets = usePresets()
  const add = useAddPreset()
  const [revision, restart] = useEditorRevision()
  const change = useChangePreset()
  const held = presetId === undefined ? undefined : presets.data?.find((one) => one.id === Number(presetId))
  const back = useSpot("/clients/presets")

  useTail(held === undefined ? [{ label: t("presets.newTitle") }] : [{ label: held.name }])

  if (presetId === undefined) {
    return (
      <PresetForm
        start={freshPreset}
        pending={add.isPending}
        error={add.error}
        key={`new:${revision}`}
        onSave={(draft, leave) => void add.mutateAsync(draft).then((made) => leave(() => navigate(`/clients/presets/${made.id}/edit`, { replace: true }))).catch(() => undefined)}
        onCancel={() => { add.reset(); restart() }}
        onClose={() => navigate(back)}
      />
    )
  }

  if (held === undefined) {
    return presets.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("presets.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  return (
    <div>
      <HeadActions>
        <button
          type="button"
          onClick={() =>
            void add
              .mutateAsync({ ...draftOf(held), name: t("templates.copyName", { name: held.name }), templates: [] })
              .then((made) => navigate(`/clients/presets/${made.id}/edit`))
          }
          disabled={add.isPending}
          className={`flex h-10 items-center ${secondary}`}
        >
          {t("templates.duplicate")}
        </button>
      </HeadActions>

      {add.error !== null && <div className="mt-2 text-sm text-alarm"><RequestProblem error={add.error} /></div>}

      <PresetForm
        key={`${held.id}:${revision}`}
        start={draftOf(held)}
        held={held}
        pending={change.isPending}
        error={change.error}
        onSave={(draft) => void change.mutateAsync({ id: held.id, draft }).then(restart).catch(() => undefined)}
        onCancel={() => { change.reset(); restart() }}
        onClose={() => navigate(back)}
        removal={(controls) => <PresetRemove {...controls} held={held} back={back} />}
      />
    </div>
  )
}
