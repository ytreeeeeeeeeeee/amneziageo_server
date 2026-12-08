import { complaint } from "@/api/auth"
import { useOpenPort, useTunnelFirewall } from "@/api/firewall"
import type { PortOwner, TunnelFirewallCheck } from "@/api/firewall"
import { secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"

export function TunnelFirewallAccess({
  id, owner, available, managed, staged, onStage,
}: {
  id?: number
  owner: PortOwner | null
  available: boolean
  managed: boolean
  staged: boolean
  onStage: (enabled: boolean) => void
}) {
  const t = useText()
  const status = useTunnelFirewall(id)
  const open = useOpenPort()
  const blocked = status.data?.checks.filter((check) => check.state === "closed" || check.state === "no-user-allow") ?? []
  if (!available && blocked.length === 0) {
    return null
  }

  return (
    <div className="space-y-2 sm:col-span-2">
      <div className="text-sm font-medium">{t("ports.vpnAccess")}</div>
      {(staged || managed) && (
        <div className="text-sm text-muted">{t(staged ? "ports.vpnOnSave" : "ports.vpnManaged")}</div>
      )}
      {available && !managed && (
        <button type="button" className={secondary} disabled={open.isPending}
          title={t("ports.vpnManageHint")}
          onClick={() => staged || owner === null ? onStage(!staged) : open.mutate(owner)}>
          {t(staged ? "ports.dontOpen" : open.isPending ? "ports.opening" : owner === null ? "ports.vpnOpenOnSave" : "ports.vpnOpen")}
        </button>
      )}
      {open.isError && <div role="alert" className="text-sm text-alarm">{t(complaint(open.error))}</div>}
      {blocked.length > 0 && (
        <div>
          <div className="mb-1 text-xs text-muted">{t("ports.vpnRuleHint")}</div>
          <ul className="space-y-2 text-sm text-warn">
            {blocked.map((check) => (
              <li key={commandFor(check)}>
                {t(warningOf(check), {
                  inbound: check.interface, source: check.source, destination: check.destination,
                  protocol: check.protocol.toUpperCase(), port: check.port,
                })}
                <code className="mt-1 block break-all text-xs text-ink-soft">{commandFor(check)}</code>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}

function warningOf(check: TunnelFirewallCheck): TextKey {
  if (check.kind === "dns") {
    return check.state === "closed" ? "ports.vpnDnsBlocked" : "ports.vpnDnsMissing"
  }

  return check.state === "closed" ? "ports.vpnForwardBlocked" : "ports.vpnForwardMissing"
}

function commandFor(check: TunnelFirewallCheck) {
  const inbound = shellWord(check.interface)
  const source = shellWord(check.source)
  const destination = shellWord(check.destination)
  return check.kind === "dns"
    ? ["ufw", "allow", "in", "on", inbound, "from", source, "to", destination, "port", check.port, "proto", shellWord(check.protocol)].join(" ")
    : ["ufw", "route", "allow", "in", "on", inbound, "out", "on", destination, "from", source].join(" ")
}

function shellWord(value: string) {
  return /^[a-zA-Z0-9._:/-]+$/.test(value) ? value : "'" + value.replaceAll("'", "'\\''") + "'"
}
