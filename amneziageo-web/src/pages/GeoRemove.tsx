import { useRemoveGeoSource } from "@/api/geo"
import type { GeoSource } from "@/api/geo"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function GeoRemove({ held, back, cancel, removed }: RemovalControls & { held: GeoSource; back: string }) {
  const t = useText()
  const remove = useRemoveGeoSource()

  return <ConfirmRemoval title={t("geo.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)}>
    <div className="break-all">{held.url}</div>
  </ConfirmRemoval>
}
