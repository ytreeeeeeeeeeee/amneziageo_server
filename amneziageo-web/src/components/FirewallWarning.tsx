import type { ReactNode } from "react"
import { Link } from "react-router-dom"
import type { TunnelFirewallCheck } from "@/api/firewall"
import { AdminDetails } from "@/components/AdminDetails"
import { CheckSpinner } from "@/components/CheckSpinner"
import { CopyCommand } from "@/components/CopyCommand"
import { checkedPath, firewallNotice } from "@/components/firewallNotice"
import { useText } from "@/i18n"
import { shellWord } from "@/shell"

export function FirewallWarnings({ checks, checking, destination, actionFor, commands = false }: {
  checks: TunnelFirewallCheck[]
  checking: boolean
  destination?: (name: string) => string | undefined
  actionFor?: (group: TunnelFirewallCheck[]) => ReactNode
  commands?: boolean
}) {
  const t = useText()
  const groups = new Map<string, TunnelFirewallCheck[]>()
  for (const check of checks) {
    const key = [check.kind, check.interface, check.state, check.source, check.destination, check.port].join("/")
    const group = groups.get(key) ?? []
    group.push(check)
    groups.set(key, group)
  }

  return Array.from(groups, ([key, group]) => {
    const notices = group.map((one) => firewallNotice(t, one))
    const { message, advice } = notices[0]
    const evidence = notices.map((one) => one.evidence).filter(Boolean)
    const missing = group[0].state === "no-user-allow"
    const to = destination?.(group[0].interface)
    const action = group.every(checkedPath) ? actionFor?.(group) : null
    const review = to && <Link className="py-1 text-brand-ink hover:underline" to={to}>{t("ports.vpnReview")}</Link>
    return (
      <div key={key} className="text-warn">
        {message} {checking && <CheckSpinner />}
        {!to && !action && t("admin.send")}
        <AdminDetails actionLink={review} afterCopy={action} text={[...evidence, advice].join("\n")}>
          {commands && missing && group.filter(checkedPath).map((one) =>
            <CopyCommand key={commandFor(one)} command={commandFor(one)} />)}
        </AdminDetails>
      </div>
    )
  })
}

function commandFor(check: TunnelFirewallCheck) {
  const inbound = shellWord(check.interface)
  const source = shellWord(check.source)
  const destination = shellWord(check.destination)
  return check.kind === "dns"
    ? ["sudo", "ufw", "allow", "in", "on", inbound, "from", source, "to", destination, "port", check.port, "proto", shellWord(check.protocol)].join(" ")
    : ["sudo", "ufw", "route", "allow", "in", "on", inbound, "out", "on", destination, "from", source].join(" ")
}
