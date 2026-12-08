import type { Outbound } from "@/api/outbounds"
import type { TemplateDnsChoice, TemplateDnsMode } from "@/api/templates"
import { Line, Pick } from "@/components/fields"
import { dnsPresets } from "@/components/dnsPolicy"
import { field } from "@/components/styles"
import { useText } from "@/i18n"

const linked = "linked:"

export function TemplateDnsField({ id, choice, links, onChange, inherit = false, disabled = false }: {
  id: string
  choice?: TemplateDnsChoice
  links: Outbound[]
  onChange: (choice: TemplateDnsChoice | undefined) => void
  inherit?: boolean
  disabled?: boolean
}) {
  const t = useText()
  const available = links.filter((one) => one.isEnabled && one.state?.carries !== false && one.dns.length > 0)
  const value = choice?.mode === "linked" ? linked + choice.outboundId : choice?.mode ?? "default"
  const missing = choice?.mode === "linked" && !available.some((one) => one.id === choice.outboundId)

  function choose(mode: string) {
    if (mode === "default") {
      onChange(undefined)
    } else if (mode.startsWith(linked)) {
      onChange({ mode: "linked", outboundId: Number(mode.slice(linked.length)) })
    } else {
      onChange({ mode: mode as TemplateDnsMode })
    }
  }

  const options = (
    <>
        {inherit && <option value="default">{t("routing.dnsDefault")}</option>}
        <option value="routing">{t("templates.geoDnsRouting")}</option>
        <option value="system">{t("dns.system")}</option>
        {(available.length > 0 || missing) && (
          <optgroup label={t("templates.geoDnsLinked")}>
            {available.map((one) => <option key={one.id} value={linked + one.id}>{one.name}</option>)}
            {missing && (
              <option value={value} disabled>
                {links.find((one) => one.id === choice?.outboundId)?.name ?? `#${choice?.outboundId}`} ({t("routing.dnsUnavailable")})
              </option>
            )}
          </optgroup>
        )}
        {dnsPresets.filter((one) => one.key !== "quad9").map((one) => (
          <option key={one.key} value={one.key}>{one.name}</option>
        ))}
        <option value="custom">{t("templates.geoDnsCustom")}</option>
    </>
  )

  if (inherit) {
    return (
      <div className="flex flex-wrap items-center gap-2">
        <label htmlFor={id} className="text-xs text-muted">{t("tab.dns")}</label>
        <select id={id} value={value} onChange={(event) => choose(event.target.value)}
                disabled={disabled} className="w-48 max-w-full rounded-md border border-line-input bg-input px-2 py-1 text-xs text-ink outline-none focus:border-brand disabled:opacity-50">
          {options}
        </select>
        {choice?.mode === "custom" && <TemplateDnsInput id={id} choice={choice} onChange={onChange} disabled={disabled} compact />}
      </div>
    )
  }

  return (
    <div className="grid gap-2 sm:grid-cols-2">
      <Pick id={id} caption={t("templates.geoDns")} value={value} onChange={choose} disabled={disabled}>
        {options}
      </Pick>
      {choice?.mode === "custom" && <TemplateDnsInput id={id} choice={choice} onChange={onChange} disabled={disabled} />}
    </div>
  )
}

function TemplateDnsInput({ id, choice, onChange, disabled, compact = false }: {
  id: string
  choice: TemplateDnsChoice
  onChange: (choice: TemplateDnsChoice) => void
  disabled?: boolean
  compact?: boolean
}) {
  const t = useText()
  const caption = t("routing.dnsAddresses")
  const value = (choice.servers ?? []).join(", ")
  const change = (servers: string) => onChange({ mode: "custom", servers: [servers] })
  return compact ? (
    <input id={`${id}-servers`} aria-label={caption} placeholder={caption} value={value}
           onChange={(event) => change(event.target.value)} disabled={disabled}
           className={`${field} py-1 text-xs sm:w-64`} />
  ) : (
    <Line id={`${id}-servers`} caption={caption} value={value} onChange={change} disabled={disabled} />
  )
}
