import { ValidationMessage } from "@/components/FormValidation"
import type { StoreStatus } from "@/api/clientUpdates"
import { AdminDetails } from "@/components/AdminDetails"
import { note } from "@/components/styles"
import { bytes } from "@/format"
import { useText } from "@/i18n"

// The room and the access of the directory of the releases.
export function ReleaseStorage({ status }: { status: StoreStatus }) {
  const t = useText()

  if (!status.writable) {
    return (
      <div role="alert" className="mt-1 text-xs text-alarm">
        <ValidationMessage>{t("clientUpdates.readOnly")}</ValidationMessage>
        <AdminDetails text={t("clientUpdates.storageAdmin")} />
      </div>
    )
  }

  return (
    <div className={note}>
      {`${t("clientUpdates.free", { size: bytes(t, status.freeBytes) })} · `}
      <span className="text-good">✓</span>
      {` ${t("clientUpdates.writable")}`}
    </div>
  )
}
