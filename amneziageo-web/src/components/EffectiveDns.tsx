import { ValidationMessage } from "@/components/FormValidation"
import { useBalancers } from "@/api/balancers"
import { useOutbounds } from "@/api/outbounds"
import type { EntryCriterion, EntryDraft } from "@/api/routingEntries"
import { useDnsDefaults } from "@/api/trafficRules"
import type { DnsPolicy } from "@/components/dnsPolicy"
import { dnsChoice, dnsPolicy, dnsPresets } from "@/components/dnsPolicy"
import { useText } from "@/i18n"

type DnsFields = Pick<EntryCriterion, "dnsMode" | "dns" | "dnsMembers">

export function DnsChoiceLabel({ rule }: { rule: DnsFields }) {
  const t = useText()
  if (rule.dnsMode === "skip") { return <>{t("routing.dnsSkip")}</> }
  const choice = dnsChoice({ ...rule, dnsMode: rule.dnsMode })
  if (choice === "system") { return <>{t("dns.system")}</> }
  return <>{dnsPresets.find((one) => one.key === choice)?.name ?? t(choice === "default" ? "routing.dnsDefault" : "routing.dnsCustom")}</>
}

export function EffectiveDns({ rule, entry }: { rule: DnsFields; entry: Pick<EntryDraft, "action" | "outbound"> }) {
  const t = useText()
  const outbounds = useOutbounds()
  const balancers = useBalancers()
  const defaults = useDnsDefaults()
  if (rule.dnsMode === "skip") { return null }
  if (entry.action === "out" && !entry.outbound && rule.dnsMode !== "system") { return null }
  const system = rule.dnsMode === "system"
  const servers = system ? [] : outbounds.data
  const groups = system ? [] : balancers.data
  if (defaults.data === undefined || servers === undefined || groups === undefined) {
    const error = defaults.error || (!system && (outbounds.error || balancers.error))
    return error ? <span className="text-alarm"><ValidationMessage>{t("routing.dnsLookupFailed")}</ValidationMessage></span>
      : <span className="text-muted">{t("page.loading")}</span>
  }
  const policy = dnsPolicy({ ...rule, dnsMode: rule.dnsMode }, entry, servers, groups, defaults.data.servers)
  return <DnsPolicyView policy={policy} />
}

export function DnsPolicyView({ policy }: { policy: DnsPolicy }) {
  const t = useText()
  if (policy.state === "blocked") { return <span className="text-muted">{t("routing.dnsUnused")}</span> }
  if (policy.state === "unavailable") { return <span className="text-alarm"><ValidationMessage>{t("routing.dnsUnavailable")}</ValidationMessage></span> }

  return <div className="flex flex-col gap-1 text-xs">
    {policy.variant !== "single" && <span className="text-muted">{t("routing.dnsRandom")}</span>}
    {policy.options.map((one, index) => <div key={one.path || index} className="min-w-0 [overflow-wrap:anywhere]">
      {policy.options.length > 1 && <span className="text-muted">{one.path}: </span>}
      {one.servers.length > 0 ? one.servers.join(", ") : <span className="text-alarm"><ValidationMessage>{t("routing.dnsMissing")}</ValidationMessage></span>}
    </div>)}
    {policy.state === "unknown" && <span className="text-muted">{t("outbounds.unknown")}</span>}
  </div>
}
