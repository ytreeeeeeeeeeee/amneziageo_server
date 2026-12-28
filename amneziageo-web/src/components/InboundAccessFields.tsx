import type { Client, Inbound } from "@/api/clients"
import type { InboundAccess } from "@/api/inboundAccess"
import { accessKeys, accessOf, legacyAccess } from "@/api/inboundAccess"
import { Links } from "@/components/fields"
import { clientItems } from "@/components/members"
import { label } from "@/components/styles"
import { useText } from "@/i18n"

export function InboundAccessFields({ id, value, legacy, clients, inherited = false, onChange }: {
  id: string
  value?: InboundAccess | null
  legacy: Inbound
  clients: Client[]
  inherited?: boolean
  onChange: (value: InboundAccess) => void
}) {
  const t = useText()
  const items = [
    ...(inherited ? [{ key: "inherit", name: t("clients.inboundEndpoint") }] : []),
    { key: "all", name: t("inbound.all") },
    { key: "interface", name: t("inbound.interface") },
    { key: "server", name: t("inbound.server") },
    ...clientItems(clients, (one) => one.config).map((one) => ({ ...one, key: `client:${one.key}` })),
  ]

  return <div className="sm:col-span-2">
    <label className={label} htmlFor={id}>{t("inbound.allowed")}</label>
    <div className="mt-1">
      <Links id={id} value={accessKeys(value ?? legacyAccess(legacy))} items={items}
        placeholder={t("inbound.none")} onChange={(keys) => onChange(accessOf(keys))} />
    </div>
  </div>
}
