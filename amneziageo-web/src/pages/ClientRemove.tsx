import { useRemoveClient } from "@/api/clients"
import type { Client } from "@/api/clients"
import { RuleLeave } from "@/components/Holders"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function ClientRemove({ held, back, cancel, removed }: RemovalControls & { held: Client; back: string }) {
  const t = useText()
  const remove = useRemoveClient()

  return <ConfirmRemoval title={t("clients.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)}>
    <div className="truncate">{held.address.join(", ")}</div>
    <RuleLeave clients={[held.name]} inbounds={[]} />
  </ConfirmRemoval>
}
