import { useText } from "@/i18n"

export function CheckSpinner() {
  const t = useText()
  return (
    <span role="status" aria-label={t("services.checking")} title={t("services.checking")}
      className="inline-block size-3 shrink-0 rounded-full border-2 border-current border-r-transparent align-middle motion-safe:animate-spin" />
  )
}
