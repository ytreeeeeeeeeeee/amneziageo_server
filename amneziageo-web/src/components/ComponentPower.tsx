import { useState } from "react"
import { useIsMutating } from "@tanstack/react-query"
import { useAwg, useSetAwg } from "@/api/awg"
import { own, useClientUpdates } from "@/api/clientUpdates"
import { useChangeComponent, useSetEmbedded } from "@/api/components"
import type { ComponentRole, InstalledComponent } from "@/api/components"
import { useProxies } from "@/api/proxies"
import { scopes } from "@/api/scopes"
import { useSubscription } from "@/api/subscription"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { CheckSpinner } from "./CheckSpinner"
import { Dialog } from "./Dialog"
import { federationRoles } from "./federationWords"
import { Knob } from "./fields"
import { RequestProblem } from "./RequestProblem"
import { primary, secondary, tool } from "./styles"

interface PowerProps {
  role: ComponentRole | "amnezia"
  disabled?: boolean
}

function Power({ role, disabled, enabled, pending, change, error, title }: PowerProps & {
  enabled: boolean
  pending: boolean
  change: (enabled: boolean) => void
  error?: unknown
  title?: string
}) {
  const t = useText()
  return <div className="flex flex-wrap items-center gap-2">
    {pending && <CheckSpinner />}
    <Knob id={`component-${role}-enabled`} title={title ?? t(federationRoles[role])}
      value={enabled} disabled={disabled || pending} onChange={change} />
    {!!error && <span className="text-sm text-alarm" role="alert"><RequestProblem error={error} /></span>}
  </div>
}

export function AwgControl({ disabled, showStatus = false }: { disabled?: boolean; showStatus?: boolean }) {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const change = useSetAwg()
  const status = useAwg(holds(user, scopes.readState) && !change.isPending)
  const [confirm, setConfirm] = useState(false)
  const state = status.data
  const may = holds(user, scopes.manageInterfaces)
  function request(enabled: boolean) {
    if (enabled) { change.mutate(true) } else { setConfirm(true) }
  }
  return <div className="flex flex-wrap items-center gap-2 text-sm">
    {showStatus && state && <span className={state.settled ? "text-muted" : "text-alarm"} role="status">
      {change.isPending ? t(change.variables ? "overview.awg.starting" : "overview.awg.stopping")
        : state.running
          ? t(state.settled ? "overview.awg.running" : "overview.awg.startIncomplete")
          : t(state.settled ? "overview.awg.stopped" : "overview.awg.stopIncomplete")}
    </span>}
    {may && state && <>
      {!state.settled && <button type="button" className={tool} disabled={disabled || change.isPending || status.isError}
        onClick={() => request(state.running)}>
        {t(state.running ? "overview.awg.retryStart" : "overview.awg.retryStop")}
      </button>}
      <Power role="amnezia" enabled={state.running} pending={change.isPending} change={request}
        disabled={disabled || status.isError} error={change.error} />
    </>}
    {status.error && <span role="alert" className="text-alarm"><RequestProblem error={status.error} /></span>}
    {confirm && <Dialog title={t("overview.awg.confirmTitle")} onClose={() => setConfirm(false)}
      actions={<div className="grid w-full auto-rows-fr gap-2 min-[480px]:grid-cols-2">
        <button type="button" className={secondary} onClick={() => setConfirm(false)}>{t("backup.cancel")}</button>
        <button type="button" className={primary} onClick={() => { setConfirm(false); change.mutate(false) }}>
          {t("overview.awg.stop")}
        </button>
      </div>}>
      <p>{t("overview.awg.confirmStop")}</p>
    </Dialog>}
  </div>
}

export function ComponentPower({ role, component, disabled }: PowerProps & { component: InstalledComponent }) {
  const user = useAppSelector((s) => s.auth.user)
  if (!component.installed) { return null }
  if (role === "amnezia") { return <AwgControl disabled={disabled} /> }
  if (!holds(user, scopes.manageAccess) || (role === "updates" && !holds(user, scopes.manageClientUpdates))
    || (role === "proxy" && !holds(user, scopes.manageProxies))) { return null }
  if (component.kind === "local" && role !== "proxy") {
    return <EmbeddedPower role={role} disabled={disabled} />
  }
  return <RuntimePower role={role} component={component} disabled={disabled} />
}

export function EmbeddedPower({ role, disabled }: { role: "subscriptions" | "updates"; disabled?: boolean }) {
  const t = useText()
  const draft = useAppSelector((state) => state.drafts.clientUpdates)
  const updates = useClientUpdates(role === "updates")
  const unsavedAccess = role === "updates" && !!draft && !!updates.data && !updates.data.isEnabled
    && (draft.source !== updates.data.source || (draft.source === own && draft.linkedOnly !== updates.data.linkedOnly))
  const subscription = useSubscription(role === "subscriptions")
  const setting = role === "updates" ? updates : subscription
  const change = useSetEmbedded(role)
  const saving = useIsMutating({ mutationKey: ["settings", role] }) > 0
  return <Power role={role} enabled={setting.data?.isEnabled ?? false}
    pending={change.isPending || setting.isPending} change={change.mutate}
    title={unsavedAccess ? t("clientUpdates.saveAccess") : undefined}
    disabled={disabled || saving || unsavedAccess || !setting.isSuccess} error={change.error ?? setting.error} />
}

function RuntimePower({ role, component, disabled }: {
  role: ComponentRole
  component: InstalledComponent
  disabled?: boolean
}) {
  const t = useText()
  const change = useChangeComponent(role)
  const localProxy = role === "proxy" && component.kind === "local"
  const proxies = useProxies(localProxy)
  const enabled = component.state === "running"
  const needsProxy = localProxy && !enabled && !proxies.data?.some(proxy => proxy.hosted && proxy.isEnabled)
  return <Power role={role} enabled={enabled} pending={change.isPending} error={change.error}
    title={needsProxy && proxies.isSuccess ? t("components.enableProxy") : undefined}
    disabled={disabled || needsProxy || (!enabled && component.state !== "stopped")}
    change={value => change.mutate(value ? "start" : "stop")} />
}
