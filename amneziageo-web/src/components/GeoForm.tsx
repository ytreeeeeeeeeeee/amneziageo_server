import { useState } from "react"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import type { EditorNavigation } from "@/components/EditorExit"
import { complaint } from "@/api/auth"
import type { GeoKind, GeoSourceDraft } from "@/api/geo"
import { Line, Part, Switch } from "@/components/fields"
import { danger, field, footer, label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { same } from "@/store/draftSlice"

export function GeoForm({
  start,
  pending,
  error,
  onSave,
  onCancel,
  onClose,
  onRemove,
}: {
  start: GeoSourceDraft
  pending: boolean
  error: unknown
  onSave: (draft: GeoSourceDraft, leave: EditorNavigation) => void
  onCancel: () => void
  onClose: () => void
  onRemove?: () => void
}) {
  const t = useText()
  const [draft, setDraft] = useState(start)
  const edited = !same(draft, start)
  const { leave, prompt } = useEditorExit(edited, pending)

  function put(change: Partial<GeoSourceDraft>) {
    setDraft({ ...draft, ...change })
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={onClose} pending={pending} />
      {prompt}
      <Part title={t("geo.partMain")}>
        <div className="sm:col-span-2">
          <Switch
            id="geo-enabled"
            caption={t("geo.enabled")}
            value={draft.isEnabled}
            onChange={(isEnabled) => put({ isEnabled })}
          />
        </div>

        <Line id="geo-name" caption={t("geo.name")} value={draft.name} onChange={(name) => put({ name })} />

        <div>
          <label className={label} htmlFor="geo-kind">
            {t("geo.kind")}
          </label>
          <select
            id="geo-kind"
            value={draft.kind}
            onChange={(e) => put({ kind: e.target.value as GeoKind })}
            className={`mt-1 ${field}`}
          >
            <option value="geoip">{t("geo.kindIp")}</option>
            <option value="geosite">{t("geo.kindSite")}</option>
          </select>
        </div>

        <Line id="geo-url" caption={t("geo.url")} value={draft.url} onChange={(url) => put({ url })} wide />
      </Part>

      {error !== null && error !== undefined && (
        <div className="text-sm text-alarm">{t(complaint(error) as TextKey)}</div>
      )}

      <div className={footer}>
        {onRemove !== undefined && (
          <button type="button" onClick={onRemove} className={`mr-auto ${danger}`}>
            {t("geo.remove")}
          </button>
        )}
        <button type="button" onClick={onCancel} disabled={!edited || pending} className={secondary}>
          {t("geo.cancel")}
        </button>
        <button
          type="button"
          onClick={() => onSave(draft, leave)}
          disabled={!edited || pending || draft.name.length === 0 || draft.url.length === 0}
          className={primary}
        >
          {pending ? t("geo.busy") : t("geo.save")}
        </button>
      </div>
    </div>
  )
}
