import { useState } from "react"
import { useBalancers, useRemoveBalancer } from "@/api/balancers"
import type { Balancer } from "@/api/balancers"
import { useOutbounds } from "@/api/outbounds"
import { useRoutingEntries } from "@/api/routingEntries"
import type { RouteLink } from "@/api/routingEntries"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { RouteReplacement } from "@/components/Holders"
import type { RouteDestination } from "@/components/Holders"
import { RequestProblem } from "@/components/RequestProblem"
import { useText } from "@/i18n"

export function BalancerRemove({ held, back, cancel, removed }: RemovalControls & { held: Balancer; back: string }) {
  const t = useText()
  const balancers = useBalancers()
  const entries = useRoutingEntries()
  const outbounds = useOutbounds()
  const remove = useRemoveBalancer()
  const [replacements, setReplacements] = useState<Record<number, RouteDestination>>({})
  const all = balancers.data ?? []
  const references = (entries.data ?? []).filter((entry) => entry.action === "out" && entry.outbound === held.name)
  const ruleLinks: RouteLink[] = references.map((entry) => ({
    id: entry.id,
    fromAction: entry.action,
    fromOutbound: entry.outbound,
    action: replacements[entry.id]?.action ?? "",
    outbound: replacements[entry.id]?.outbound ?? "",
  }))

  return <ConfirmRemoval title={t("balancers.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    disabled={!entries.isSuccess || ruleLinks.some((link) => !link.action)}
    target={{ id: held.id, ruleLinks }} onSuccess={() => removed(back)} onError={() => void entries.refetch()}>
    <div className="truncate">{held.members.join(", ")}</div>
    {references.length > 0 && <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 [&_select]:truncate">
      {references.map((entry) => <RouteReplacement key={entry.id} id={`remove-balancer-rule-${entry.id}`}
        ruleName={entry.isDefault ? t("routing.defaultRow") : entry.name} previous={held.name}
        outbounds={outbounds.data ?? []} groups={all} value={replacements[entry.id]} disabled={remove.isPending}
        onChange={(destination) => setReplacements((saved) => ({ ...saved, [entry.id]: destination }))} />)}
    </div>}
    {entries.isPending && <div className="text-sm text-muted">{t("rules.loading")}</div>}
    {entries.isError && <div className="text-sm text-alarm"><RequestProblem error={entries.error} /></div>}
  </ConfirmRemoval>
}
