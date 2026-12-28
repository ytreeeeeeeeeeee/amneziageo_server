import { useRoutingEntries } from "@/api/routingEntries"
import { useRemoveTrafficRule } from "@/api/trafficRules"
import type { TrafficRule } from "@/api/trafficRules"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { RemovalLinks } from "@/components/Holders"
import { ruleItems } from "@/components/members"
import { RequestProblem } from "@/components/RequestProblem"
import { useText } from "@/i18n"
import { useSpot } from "@/store/spots"

export function RuleRemove({ held, cancel, removed }: RemovalControls & { held: TrafficRule }) {
  const t = useText()
  const back = useSpot("/routing/addresses")
  const remove = useRemoveTrafficRule()
  const rules = useRoutingEntries()
  const entries = (rules.data ?? []).filter((one) => one.ruleIds.includes(held.id))

  return <ConfirmRemoval title={t("rules.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    disabled={!rules.isSuccess || entries.length > 0}
    target={held.id} onSuccess={() => removed(back)}>
    <div className="truncate">{held.targets.join(", ") || t("rules.anything")}</div>
    {rules.isPending && <div>{t("rules.loading")}</div>}
    {rules.isError && <div className="text-alarm"><RequestProblem error={rules.error} /></div>}
    {entries.length > 0 && <RemovalLinks caption={t("routing.usedByEntries")}
      items={ruleItems(entries.map((one) => one.isDefault ? { ...one, name: t("routing.defaultRow") } : one))} />}
  </ConfirmRemoval>
}
