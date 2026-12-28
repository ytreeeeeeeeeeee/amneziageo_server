import { useClients } from "@/api/clients"
import type { Config } from "@/api/configs"
import { useRemoveConfig } from "@/api/configs"
import { RemovalLinks, RuleLeave } from "@/components/Holders"
import { clientItems } from "@/components/members"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function ConfigRemove({ held, back, cancel, removed }: RemovalControls & { held: Config; back: string }) {
  const t = useText()
  const remove = useRemoveConfig()
  const clients = useClients()
  const mine = (clients.data ?? []).filter((one) => one.configId === held.id)

  return <ConfirmRemoval title={t("configs.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)}>
    <div className="truncate">{held.address.join(", ")}</div>
    <RemovalLinks caption={t("configs.clients")} items={clientItems(mine)} />
    <RuleLeave clients={mine.map((one) => one.name)} inbounds={[held.name]} />
  </ConfirmRemoval>
}
