import { useId, useState } from "react"
import { useFederationRoles } from "@/api/federation"
import type { FederationPeer, FederationPolicy, FederationReplicationRole, FederationRole, RoleDirection } from "@/api/federation"
import { federationRoles } from "@/components/federationWords"
import { FederationServiceResult, PeerFields, PeerRow } from "@/components/FederationServiceResult"
import { Help, Knob, Switch } from "@/components/fields"
import { changePermission, type Permission } from "@/components/peerDraft"
import { field, label } from "@/components/styles"
import { useText } from "@/i18n"

const publishHint = {
  amnezia: "federation.publishAmnezia",
  subscriptions: "federation.publishSubscriptions",
  updates: "federation.publishUpdates",
  proxy: "federation.publishProxy",
} as const

function sharesProfiles(role: FederationRole): role is FederationReplicationRole {
  return role === "amnezia" || role === "subscriptions"
}

export function FederationPolicyCard({ peer, edit, canShare, services, locked, setDraft }: {
  services: RoleDirection[]
  locked: boolean
  peer: FederationPeer
  edit: FederationPolicy
  canShare: boolean
  setDraft: (policy: FederationPolicy) => void
}) {
  const t = useText()
  const id = useId()
  const installed = useFederationRoles().data ?? []
  const https = window.location.protocol === "https:"
  const canEditCopies = canShare && https

  function change(role: FederationRole, permission: Permission, value: boolean) {
    setDraft(changePermission(edit, role, permission, value))
  }

  const restricted = canShare && !https ? t("federation.replicaHttps") : undefined
  return <>
    {services.map((service) => {
      const { role, direction, profiles } = service
      const one = edit.roles.find((item) => item.role === role)
      if (!one) { return null }
      const local = installed.includes(role)
      const copies = sharesProfiles(role) && (profiles ?? role === "subscriptions")
      const configuredIn = direction === "receive" || direction === "both"
      const configuredOut = direction === "send" || direction === "both"
      const receive = configuredIn && (one.receiveEnabled ?? one.receiveCatalog)
      const send = configuredOut && one.sendCatalog
      const title = services.length === 1 ? t("federation.sync") : t(federationRoles[role])
      return <section className="divide-y divide-line" key={role} aria-label={t(federationRoles[role])} aria-busy={locked}>
        <PeerRow title={title} icon="refresh">
          <PeerFields>
            <div className="grid gap-y-3 [&>div]:w-28 [&>div]:justify-between">
              <Switch id={`federation-${role}-receive`} caption={t("federation.receive")} value={receive}
                disabled={locked || !configuredIn || copies && (!canEditCopies || !local && !receive)}
                title={copies ? restricted : undefined}
                onChange={(value) => change(role, "receiveEnabled", value)} />
              <Switch id={`federation-${role}-send`} caption={t("federation.send")} value={send}
                disabled={locked || !configuredOut || !local && !send || one.publishToClients && !canEditCopies}
                title={one.publishToClients ? restricted : undefined}
                onChange={(value) => change(role, "sendCatalog", value)} />
            </div>
            <FederationServiceResult peer={peer} service={service} />
          </PeerFields>
        </PeerRow>
        {local && (copies || configuredOut) && <PeerRow title={t("federation.access")} icon="shield">
          <div className="flex flex-wrap items-end gap-x-6 gap-y-4">
            {copies && <div className="w-full max-w-80">
              <ServerType own={one.own} disabled={locked || !canEditCopies}
                onChange={(value) => change(role, "own", value)} />
            </div>}
            {copies && configuredIn && one.own && <div className="py-2">
              <Switch id={`${id}-${role}-allowRecovery`} caption={t("federation.allowRecovery")}
                value={!!one.allowRecovery && receive} disabled={locked || !canEditCopies || !receive}
                title={restricted} onChange={(value) => change(role, "allowRecovery", value)} />
            </div>}
            {configuredOut && <div className="w-full max-w-64">
              <SettingLabel id={`${id}-${role}-publish`} caption={t("federation.publishToClients")} text={t(publishHint[role])} />
              <div className="mt-1 flex h-10 items-center" title={restricted}>
                <Knob id={`${id}-${role}-publish`} title={t("federation.publishToClients")}
                  value={one.publishToClients && send} disabled={locked || !canEditCopies || !send}
                  onChange={(value) => change(role, "publishToClients", value)} />
              </div>
            </div>}
          </div>
        </PeerRow>}
      </section>
    })}
  </>
}

function ServerType({ own, disabled, onChange }: {
  own: boolean
  disabled: boolean
  onChange: (own: boolean) => void
}) {
  const t = useText()
  const id = useId()
  return <div className="min-w-0">
    <SettingLabel id={id} caption={t("federation.ownership")} text={t(own ? "federation.ownHint" : "federation.trustedHint")} />
    <select id={id} className={`mt-1 ${field}`} disabled={disabled} value={own ? "own" : "trusted"}
      onChange={(event) => onChange(event.target.value === "own")}>
      <option value="trusted">{t("federation.trustedServer")}</option>
      <option value="own">{t("federation.ownServer")}</option>
    </select>
  </div>
}

function SettingLabel({ id, caption, text }: { id: string; caption: string; text: string }) {
  const [placement, setPlacement] = useState<"above" | "below" | null>(null)
  const hint = id + "-hint"

  function show(button: HTMLButtonElement) {
    setPlacement(button.getBoundingClientRect().top < 200 ? "below" : "above")
  }

  return <div className="relative flex items-center gap-1">
    <label className={label} htmlFor={id}>{caption}</label>
    <button type="button" className="-my-1 inline-flex size-6 items-center justify-center"
      aria-label={caption} aria-describedby={hint}
      onPointerEnter={(event) => {
        if (event.pointerType === "mouse") { show(event.currentTarget) }
      }}
      onPointerLeave={(event) => {
        if (event.pointerType === "mouse" && document.activeElement !== event.currentTarget) { setPlacement(null) }
      }}
      onFocus={(event) => show(event.currentTarget)} onBlur={() => setPlacement(null)}
      onClick={(event) => {
        event.currentTarget.focus()
        show(event.currentTarget)
      }}
      onKeyDown={(event) => {
        if (event.key === "Escape") { setPlacement(null) }
      }}>
      <Help />
    </button>
    <span role="tooltip" id={hint} hidden={!placement}
      className={`absolute left-0 z-20 w-80 max-w-full rounded-lg border border-line bg-surface p-3 text-xs text-ink shadow-lg
        ${placement === "below" ? "top-full mt-2" : "bottom-full mb-2"}`}>
      {text}
    </span>
  </div>
}
