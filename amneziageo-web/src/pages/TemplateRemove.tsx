import { useClients } from "@/api/clients"
import type { Template } from "@/api/templates"
import { useRemoveTemplate } from "@/api/templates"
import { RemovalLinks } from "@/components/Holders"
import { clientItems } from "@/components/members"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function TemplateRemove({ held, back, cancel, removed }: RemovalControls & { held: Template; back: string }) {
  const t = useText()
  const remove = useRemoveTemplate()
  const clients = useClients()

  return <ConfirmRemoval title={t("templates.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)}>
    <div>
      {t("templates.addressesCount", { count: String(held.allowedIps.length) })}
    </div>
    {held.clients > 0 && <RemovalLinks caption={t("templates.partClients")}
      items={clientItems((clients.data ?? []).filter((one) => one.templateId === held.id))} />}
  </ConfirmRemoval>
}
