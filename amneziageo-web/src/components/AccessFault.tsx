import { AdminDetails } from "@/components/AdminDetails"
import { accessAdvice } from "@/components/accessAdvice"
import { useText } from "@/i18n"

export function AccessFault({ fault }: { fault: string }) {
  const t = useText()
  return (
    <div role="alert" className="text-sm text-alarm">
      {t("access.stopped")}
      <AdminDetails text={accessAdvice(t, fault)} />
    </div>
  )
}
