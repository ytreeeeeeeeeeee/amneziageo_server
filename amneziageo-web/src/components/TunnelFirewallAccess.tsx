import { ValidationMessage } from "@/components/FormValidation"
import { RequestProblem } from "@/components/RequestProblem"
import { useEffect, useRef, useState } from "react"
import { useLocation } from "react-router-dom"
import { FirewallWarnings } from "@/components/FirewallWarning"
import { useAllowTunnel, useOpenPort, useTunnelFirewall } from "@/api/firewall"
import type { PortOwner, TunnelFirewallCheck } from "@/api/firewall"
import { Dialog } from "@/components/Dialog"
import { CheckSpinner } from "@/components/CheckSpinner"
import { firewallNotice } from "@/components/firewallNotice"
import { primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"

export function TunnelFirewallAccess({
  id, owner, available, managed, staged, onStage, ufw,
}: {
  ufw: boolean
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
  const allow = useAllowTunnel()
  const [confirm, setConfirm] = useState<{ id: number; checks: TunnelFirewallCheck[] } | null>(null)
  const blocked = status.data?.checks.filter((check) => check.state === "closed" || check.state === "no-user-allow") ?? []
  const canAllow = owner?.kind === "endpoint" && owner.id === id && available && ufw
  const area = useRef<HTMLDivElement>(null)
  const { hash } = useLocation()
  const visible = available || blocked.length > 0 || status.isError
  useEffect(() => {
    if (hash === "#vpn-firewall" && visible) {
      area.current?.focus()
      area.current?.scrollIntoView({ block: "center" })
    }
  }, [hash, visible])
  if (!visible) {
    return null
  }

  function actionFor(checks: TunnelFirewallCheck[]) {
    if (!canAllow || id === undefined) {
      return null
    }
    const waiting = allow.isPending && allow.variables.id === id && allow.variables.checks.includes(checks[0])
    const request = { id, checks }
    return (
      <button type="button" className="inline-flex items-center gap-1 py-1 text-xs text-brand-ink hover:underline"
        disabled={allow.isPending || status.isFetching} aria-busy={waiting}
        onClick={() => checks[0].state === "closed" ? setConfirm(request) : allow.mutate(request)}>
        {waiting && <CheckSpinner />}
        {t(waiting ? "ports.opening" : "ports.allowPath")}
      </button>
    )
  }

  return (
    <div ref={area} id="vpn-firewall" tabIndex={-1} className="space-y-2 sm:col-span-2">
      <div className="text-sm font-medium">{t("ports.vpnAccess")}</div>
      {(staged || managed) && (
        <div className="text-sm text-muted">{t(staged ? "ports.vpnOnSave" : "ports.vpnManaged")}</div>
      )}
      {available && !managed && (id === undefined || staged || (blocked.length === 0 && status.isSuccess && !status.isFetching)) && (
        <button type="button" className={secondary} disabled={open.isPending}
          title={t("ports.vpnManageHint")}
          onClick={() => staged || owner === null ? onStage(!staged) : open.mutate(owner)}>
          {t(staged ? "ports.dontOpen" : open.isPending ? "ports.opening" : owner === null ? "ports.vpnOpenOnSave" : "ports.vpnOpen")}
        </button>
      )}
      {open.isError && <div role="alert" className="text-sm text-alarm"><RequestProblem error={open.error} /></div>}
      {status.isError && (
        <div role="alert" className="text-sm text-alarm">
          <ValidationMessage>{t("ports.tunnelCheckFailed")}</ValidationMessage> <button type="button" className="text-brand-ink hover:underline"
            disabled={status.isFetching} onClick={() => void status.refetch()}>{t("ports.retry")}</button>
        </div>
      )}
      <FirewallWarnings checks={blocked} checking={status.isFetching && !allow.isPending} actionFor={actionFor} commands />
      {blocked.length > 0 && available && ufw && !canAllow && (
        <div className="text-sm text-muted">{t("ports.saveBeforeAllow")}</div>
      )}
      {allow.isError && allow.variables.id === id && blocked.length > 0 && (
        <div role="alert" className="text-sm text-alarm"><RequestProblem error={allow.error} /></div>
      )}
      {confirm && canAllow && confirm.id === id && (
        <Dialog title={t("ports.allowException")} onClose={() => setConfirm(null)} actions={
          <>
            <button type="button" className={secondary} onClick={() => setConfirm(null)}>{t("action.cancel")}</button>
            <button type="button" className={primary} onClick={() => { setConfirm(null); allow.mutate(confirm) }}>
              {t("ports.allowPath")}
            </button>
          </>
        }>
          {confirm.checks.map(check => <p key={check.protocol} className="wrap-anywhere">{firewallNotice(t, check).evidence}</p>)}
          <p className="mt-2">{t("ports.exceptionHint")}</p>
        </Dialog>
      )}
    </div>
  )
}
