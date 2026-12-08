import { useBalancers } from "@/api/balancers"
import { useOutbounds } from "@/api/outbounds"
import { useRoutingEntries } from "@/api/routingEntries"
import type { RouteLink, RoutingEntry } from "@/api/routingEntries"
import { connectionCaption, connectionRoot } from "@/components/outboundConnections"
import { LinkLine, Links, Part, Pick } from "@/components/fields"
import { balancerItems, gone, ruleItems } from "@/components/members"
import { label } from "@/components/styles"
import { useText } from "@/i18n"

export function RuleLeave({ clients, inbounds }: { clients: string[]; inbounds: string[] }) {
  const t = useText()
  const { left, off } = gone(useRoutingEntries().data ?? [], clients, inbounds)

  return <>
    {left.length > 0 && <div className="text-[13px] text-muted">{`${t("clients.removeRules")}: `}<LinkLine items={ruleItems(left)} /></div>}
    {off.length > 0 && <div className="text-[13px] text-muted">{`${t("clients.removeRulesOff")}: `}<LinkLine items={ruleItems(off)} /></div>}
  </>
}

export function WayUse({ name, balancers, onBalancers, ruleLinks = [], onRuleLinks }: {
  name: string
  balancers?: number[]
  onBalancers?: (balancers: number[]) => void
  ruleLinks?: RouteLink[]
  onRuleLinks: (links: RouteLink[] | undefined) => void
}) {
  const t = useText()
  const entries = useRoutingEntries()
  const all = entries.data ?? []
  const outbounds = useOutbounds().data ?? []
  const groups = useBalancers().data ?? []
  const linked = (one: RouteLink | RoutingEntry) => one.action === "out" && one.outbound === name
  const changes = new Map(ruleLinks.map((one) => [one.id, one]))
  const selected = all.filter((one) => linked(changes.get(one.id) ?? one)).map((one) => String(one.id))
  const holding = groups.filter((one) => one.members.includes(name))

  function put(links: RouteLink[]) {
    onRuleLinks(links.length === 0 ? undefined : links)
  }

  function pick(ids: string[]) {
    const picked = new Set(ids)
    const before = new Set(selected)
    for (const one of all) {
      const id = String(one.id)
      const now = picked.has(id)
      if (now === before.has(id)) {
        continue
      }

      if (changes.has(one.id)) {
        changes.delete(one.id)
      } else {
        changes.set(one.id, {
          id: one.id, fromAction: one.action, fromOutbound: one.outbound, action: now ? "out" : "", outbound: now ? name : "",
        })
      }
    }
    put([...changes.values()])
  }

  function replace(link: RouteLink, value: string) {
    const action = value.startsWith("out:") ? "out" : value === "direct" || value === "block" ? value : ""
    const outbound = action === "out" ? value.slice(4) : ""
    put(ruleLinks.map((one) => one.id === link.id ? { ...one, action, outbound } : one))
  }

  const items = ruleItems(all.map((one) => one.isDefault ? { ...one, name: t("routing.defaultRow") } : one))
  const removals = ruleLinks.filter((one) => !linked(one))
  return <Part title={t("outbounds.partUse")}>
    <div className="min-w-0 sm:col-span-2">
      <label className={label} htmlFor="way-rules">{t("routing.table")}</label>
      <div className="mt-1"><Links id="way-rules" value={selected} items={items}
        placeholder={t(entries.isPending ? "rules.loading" : "routing.addRuleLink")}
        onChange={!entries.isSuccess ? undefined : pick} /></div>
      {removals.length > 0 && <div className="mt-3 grid gap-2 sm:grid-cols-2">
        {removals.map((one) => {
          const item = items.find((item) => item.key === String(one.id))
          return <Pick key={one.id} id={`way-rule-${one.id}`}
            caption={t("routing.newRuleRoute", { name: item?.name ?? String(one.id) })}
            value={one.action === "out" ? `out:${one.outbound}` : one.action} onChange={(value) => replace(one, value)}>
            <option value="">{t("rules.pick")}</option>
            <option value="direct">{t("rules.actionDirect")}</option>
            <option value="block">{t("rules.actionBlock")}</option>
            <optgroup label={t("routing.linkedServers")}>
              {outbounds.filter((way) => way.name !== name && way.kind !== "local").map((way) => (
                <option key={way.id} value={`out:${way.name}`}>
                  {connectionRoot(way, outbounds).name} · {connectionCaption(t, way)}
                </option>
              ))}
            </optgroup>
            <optgroup label={t("routing.balancers")}>
              {groups.filter((way) => way.name !== name).map((way) => <option key={way.id} value={`out:${way.name}`}>{way.name}</option>)}
            </optgroup>
          </Pick>
        })}
      </div>}
    </div>
    {onBalancers && <div className="sm:col-span-2">
      <span className={label}>{t("rules.balancers")}</span>
      <div className="mt-1"><Links id="way-balancers" value={(balancers ?? holding.map((one) => one.id)).map(String)}
        items={balancerItems(groups)} placeholder={t("outbounds.addBalancer")}
        fixed={holding.filter((one) => one.members.length === 1).map((one) => String(one.id))} onChange={(keys) => onBalancers(keys.map(Number))} /></div>
    </div>}
  </Part>
}

export function WayHolders({ name }: { name: string }) {
  const t = useText()
  const entries = (useRoutingEntries().data ?? []).filter((one) => one.action === "out" && one.outbound === name)
  const groups = (useBalancers().data ?? []).filter((one) => one.members.includes(name))

  return <>
    {entries.length > 0 && <div className="text-[13px] text-muted">{`${t("routing.table")}: `}<LinkLine items={ruleItems(entries)} /></div>}
    {groups.length > 0 && <div className="text-[13px] text-muted">{`${t("rules.balancers")}: `}<LinkLine items={balancerItems(groups)} /></div>}
  </>
}
