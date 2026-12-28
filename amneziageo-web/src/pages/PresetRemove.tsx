import { useRemovePreset } from "@/api/presets"
import type { Preset } from "@/api/presets"
import { useDefaultTemplate, useTemplates } from "@/api/templates"
import { RemovalLinks } from "@/components/Holders"
import { templateItems } from "@/components/members"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function PresetRemove({ held, back, cancel, removed }: RemovalControls & { held: Preset; back: string }) {
  const t = useText()
  const remove = useRemovePreset()
  const templates = useTemplates()
  const defaults = useDefaultTemplate().data
  const all = defaults === undefined ? (templates.data ?? []) : [{ ...defaults, name: t("clients.noTemplate") }, ...(templates.data ?? [])]

  return <ConfirmRemoval title={t("presets.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)}>
    <div>{t("presets.removeNote")}</div>
    {held.templateIds.length > 0 && <RemovalLinks caption={t("presets.partTemplates")}
      items={templateItems(all.filter((one) => held.templateIds.includes(one.id)))} />}
  </ConfirmRemoval>
}
