import { FieldError, ValidationMessage } from "@/components/FormValidation"
import { FormFooter } from "@/components/FormFooter"
import type { Removal } from "@/components/FormFooter"
import { RequestDetails } from "@/components/RequestProblem"
import { useLayoutEffect, useRef, useState } from "react"
import { TunnelFirewallAccess } from "@/components/TunnelFirewallAccess"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import type { EditorNavigation } from "@/components/EditorExit"
import { InboundAccessFields } from "@/components/InboundAccessFields"
import { Link } from "react-router-dom"
import { span } from "@/address"
import { complaint } from "@/api/auth"
import { tunnelFault } from "@/api/tunnelAddressConflict"
import { isPlainObfuscation, plainObfuscation } from "@/api/plainWireGuard"
import { downedOf, failure, useConfigIpv6, useConfigs, useFreshConfig, useImportConfig, useKeyPair, usePresharedKey, useCpsProfile } from "@/api/configs"
import type { ConfigDraft, ConfigIpv6, Obfuscation } from "@/api/configs"
import { useClients } from "@/api/clients"
import { useOutbounds } from "@/api/outbounds"
import { interfaceNameFault, interfaceNameValue } from "@/components/interfaceNames"
import { useDnsCheck, useResolver } from "@/api/dns"
import { usePortState } from "@/api/firewall"
import { useRoutingEntries } from "@/api/routingEntries"
import type { Holding, PortOwner } from "@/api/firewall"
import { scopes } from "@/api/scopes"
import { AppCaption } from "@/components/AppMark"
import { DnsOutcome, DnsServerChoice } from "@/components/DnsField"
import { ObfuscationFields } from "@/components/Obfuscation"
import { headerProtectionChange, headerProtectionMtu } from "@/components/headerProtection"
import { KeepQuestion, PortNote } from "@/components/PortNote"
import { Count, Flag, Hinted, Line, LinkLine, Links, ListLine, Part, Regenerate, Switch } from "@/components/fields"
import { clientItems, few, names, ruleItems } from "@/components/members"
import { manual, useOpening } from "@/components/opening"
import { pathFault, portFault, usePathHolders, useServicesHolders, useSocketHolders } from "@/components/ports"
import { field, label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { Text, TextKey } from "@/i18n"
import { holds } from "@/store/authSlice"
import { same } from "@/store/draftSlice"
import { useAppSelector } from "@/store/hooks"

export function ConfigForm({
  start,
  publicKey,
  self,
  pending,
  error,
  fault = "",
  faultOf = "",
  onSave,
  onCancel,
  onClose,
  removal,
  importable = false,
}: {
  start: ConfigDraft
  publicKey: string
  self?: number
  pending: boolean
  error: unknown
  fault?: string
  faultOf?: string
  onSave: (draft: ConfigDraft, holding: Holding, leave: EditorNavigation) => void
  onCancel: () => void
  onClose: () => void
  removal?: Removal
  importable?: boolean
}) {
  const t = useText()
  const keys = useKeyPair()
  const shared = usePresharedKey()
  const configs = useConfigs().data ?? []
  const outbounds = useOutbounds().data ?? []
  const nameCustomized = useRef(self !== undefined)
  const nameChanges = useRef(0)
  const user = useAppSelector((s) => s.auth.user)
  const allClients = useClients().data ?? []
  const members = clientItems(allClients.filter((one) => one.configId === self))
  const rules = useRoutingEntries().data ?? []
  const mayRoute = holds(user, scopes.manageRouting)
  const naming = start.name.length === 0 ? [] : rules.filter((one) => names(one, "inbounds", start.name))
  const lastOnes = naming.filter((one) => one.inbounds.length === 1).map((one) => String(one.id))
  const ruled = ruleItems(
    rules.filter((one) => one.inbounds.length > 0),
    (one) => few(one.inbounds, (count) => t("templates.more", { count: String(count) })),
  )
  const anywhere = rules.filter((one) => one.inbounds.length === 0)
  const others = configs.filter((one) => one.id !== self)
  const saved = configs.find((one) => one.id === self)
  const opened = saved?.opened ?? false
  const { able, reach, ufw } = useOpening(scopes.manageInterfaces)
  const [opening, setOpening] = useState(false)
  const [asking, setAsking] = useState(false)
  const taken = useServicesHolders()
  const claimed = [...usePathHolders({ config: self }), ...useSocketHolders({ config: self })]
  const [draft, setDraft] = useState(start)
  const [obfuscationRevision, setObfuscationRevision] = useState(0)
  const profile = useCpsProfile("configs")
  const [amnezia, setAmnezia] = useState(!isPlainObfuscation(start.obfuscation))
  const fresh = useFreshConfig(!amnezia && isPlainObfuscation(draft.obfuscation), start.name)
  const applied = amnezia ? draft : {
    ...draft,
    obfuscation: {
      ...plainObfuscation(),
      cpsProfile: start.obfuscation.cpsProfile === undefined ? undefined : null,
    },
  }
  const [shown, setShown] = useState(publicKey)
  const [submitted, setSubmitted] = useState<ConfigDraft | null>(null)
  const read = useImportConfig()
  const ipv6 = useConfigIpv6()
  const ipv6Requests = useRef(0)
  const addressChanges = useRef(0)
  const identity = useRef({ id: self, active: true })
  const [ipv6Result, setIpv6Result] = useState<ConfigIpv6 | null>(null)
  const [ipv6Error, setIpv6Error] = useState<unknown>(null)
  useLayoutEffect(() => {
    const held = { id: self, active: true }
    identity.current = held
    return () => { held.active = false }
  }, [self])
  const [text, setText] = useState("")
  const failed = error !== null && error !== undefined
  const said = failed ? failure(t, error) : fault
  const proxy = (failed ? downedOf(error)?.error : faultOf) === "websocket-down" ? said : ""
  const port = portFault(t, draft.listenPort, [])
  const portReply = submitted !== null && same(applied, submitted) && ["port-busy", "udp-identity-taken"].includes(downedOf(error)?.error ?? faultOf) ? said : ""
  const services = draft.servicesPort === 0 ? "" : portFault(t, draft.servicesPort, taken)
  const servicesAt = draft.servicesPort > 0 ? draft.servicesPort : draft.listenPort
  const servicesWere = start.servicesPort > 0 ? start.servicesPort : start.listenPort
  const udpMoved = saved === undefined || draft.listenPort !== start.listenPort
  const tcpMoved = saved === undefined || servicesAt !== servicesWere
  const udpAhead = able && opened && udpMoved
  const tcpAhead = able && opened && tcpMoved
  const udp = usePortState(draft.listenPort, draft.isEnabled && !draft.udpPrivate && !udpAhead && !opening, "udp")
  const tcp = usePortState(servicesAt, draft.isEnabled && !tcpAhead && !opening)
  const udpLabel = `${draft.listenPort}/udp`
  const tcpLabel = `${servicesAt}/tcp`
  const previous =
    opened && saved?.isEnabled === true && draft.isEnabled
      ? [
          ...(!start.udpPrivate && !draft.udpPrivate && draft.listenPort !== start.listenPort ? [`${start.listenPort}/udp`] : []),
          ...(servicesAt !== servicesWere ? [`${servicesWere}/tcp`] : []),
        ]
      : []
  const socket = pathFault(t, draft.webSocketPath, draft.webSocket ? servicesAt : null, claimed)
  const name = interfaceNameFault(t, draft.name, [...others.map((one) => one.name), ...(self !== undefined && interfaceNameValue(draft.name) === start.name ? [] : outbounds.map((one) => one.name))])
  const address = addressFault(t, draft.address)
  const host = hostFault(t, draft)
  const retry = faultOf === "inbound-access-not-applied" || failed && complaint(error) === "inbound.notApplied"
  const changed = !same(draft, start) || amnezia === isPlainObfuscation(start.obfuscation)
  const owner: PortOwner | null = saved?.isEnabled === true && !changed ? { kind: "endpoint", id: saved.id } : null
  const staged = opening && applied.isEnabled
  const edited = retry || !same(applied, start) || staged
  const { leave, prompt } = useEditorExit(edited || text.length > 0, pending || read.isPending || profile.isPending)
  const check = useDnsCheck({ id: self, config: applied })
  const files = useResolver(false).data?.filesMode
  const ready =
    (self === undefined || edited) &&
    !pending &&
    !ipv6.isPending &&
    !read.isPending &&
    !profile.isPending &&
    (!amnezia || !isPlainObfuscation(draft.obfuscation)) &&
    draft.name.length > 0 &&
    [port, services, socket, name, address, host].every((one) => one.length === 0)
  const twisted = !same({ ...applied.obfuscation, cpsProfile: null }, { ...start.obfuscation, cpsProfile: null })

  function put(change: Partial<ConfigDraft>) {
    if (change.address !== undefined) {
      addressChanges.current++
      setIpv6Result(null)
      setIpv6Error(null)
    }
    setDraft((current) => {
      const next = { ...current, ...change }
      if (change.address !== undefined && !change.address.includes(next.ipv6AutoAddress ?? "")) {
        next.ipv6AutoAddress = ""
      }
      return next
    })
  }

  async function refreshIpv6() {
    const request = ++ipv6Requests.current
    const revision = addressChanges.current
    const id = self
    const owner = identity.current
    const current = () => owner.active && owner === identity.current && request === ipv6Requests.current && revision === addressChanges.current
    setIpv6Result(null)
    setIpv6Error(null)
    try {
      const found = await ipv6.mutateAsync({ id, address: [...draft.address], ipv6AutoAddress: draft.ipv6AutoAddress ?? "" })
      if (!current()) {
        return
      }
      setDraft((held) => current() ? { ...held, address: found.address, ipv6AutoAddress: found.ipv6AutoAddress } : held)
      setIpv6Result(found)
    } catch (error) {
      if (current()) {
        setIpv6Error(error)
      }
    }
  }

  // Saves, asking first whether the ports the panel held open before they moved are closed.
  function save() {
    if (previous.length > 0 && able && ufw) {
      setAsking(true)
      return
    }

    setSubmitted(applied)
    onSave(applied, staged ? { opened: true } : {}, leave)
  }

  function protocol(enabled: boolean) {
    if (enabled) {
      const cover = isPlainObfuscation(draft.obfuscation) ? fresh.data?.obfuscation : draft.obfuscation
      if (cover === undefined || isPlainObfuscation(cover)) {
        return
      }

      setDraft({
        ...draft,
        mtu: headerProtectionMtu(draft.mtu, draft.obfuscation.headerProtectionKey),
        obfuscation: { ...cover, ...headerProtectionChange(cover, false) },
      })
    }

    setAmnezia(enabled)
  }

  function twist(change: Partial<Obfuscation>, generated = false) {
    setDraft((current) => ({
      ...current,
      mtu: generated ? headerProtectionMtu(current.mtu, current.obfuscation.headerProtectionKey) : current.mtu,
      obfuscation: { ...current.obfuscation, ...change },
    }))
  }

  async function pair() {
    const made = await keys.mutateAsync()
    setDraft((current) => ({ ...current, privateKey: made.privateKey }))
    setShown(made.publicKey)
  }

  async function secret() {
    const made = await shared.mutateAsync()
    put({ presharedKey: made.key })
  }

  async function take() {
    addressChanges.current++
    ipv6Requests.current++
    setIpv6Result(null)
    setIpv6Error(null)
    const revision = nameChanges.current
    const found = await read.mutateAsync({ name: nameCustomized.current ? draft.name : "", text }).catch(() => null)
    if (found === null) {
      return
    }
    setDraft((current) => ({
      ...current,
      name: nameChanges.current === revision ? found.name : current.name,
      listenPort: found.listenPort,
      address: found.address,
      ipv6AutoAddress: "",
      dns: found.dns,
      allowedIps: found.allowedIps,
      mtu: found.mtu,
      keepalive: found.keepalive,
      privateKey: found.privateKey ?? "",
      obfuscation: found.obfuscation,
    }))
    profile.reset()
    setObfuscationRevision((value) => value + 1)
    setAmnezia(!isPlainObfuscation(found.obfuscation))
    setShown(found.publicKey)
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={onClose} pending={pending || read.isPending || profile.isPending} />
      {prompt}
      <Part title={t("configs.network")}>
        <div className="flex flex-wrap gap-x-8 gap-y-3 sm:col-span-2">
          <Switch
            id="config-on"
            caption={t("configs.enabled")}
            value={draft.isEnabled}
            onChange={(value) => put({ isEnabled: value })}
          />
          <Switch
            id="config-default"
            caption={t("configs.default")}
            value={draft.isDefault}
            onChange={(value) => put({ isDefault: value })}
            disabled={saved?.isDefault === true}
            title={saved?.isDefault === true ? t("configs.defaultHeld") : undefined}
          />
        </div>
        <Line
          id="config-name"
          caption={t("configs.name")}
          value={draft.name}
          onChange={(value) => {
            nameCustomized.current = true
            nameChanges.current++
            put({ name: value })
          }}
          fault={name}
        />
        <Line
          id="config-host"
          caption={t("configs.host")}
          value={draft.host}
          onChange={(value) => put({ host: value })}
          fault={host}
        />
        <Count
          id="config-port"
          caption={t("configs.port")}
          value={draft.listenPort}
          onChange={(value) => put({ listenPort: value })}
          fault={port || portReply}
          note={
            draft.isEnabled && !draft.udpPrivate && (
              <PortNote
                port={udpLabel}
                state={udp.data?.state}
                checking={udp.isFetching}
                ahead={udpAhead}
                able={able}
                manual={manual(t, reach, udpLabel, "configs.portClosed")}
                owner={owner}
                staged={staged}
                onStage={setOpening}
              />
            )
          }
        />
        <Flag
          id="config-udp-private"
          caption={t("configs.udpPrivate")}
          value={draft.udpPrivate}
          onChange={(value) => put({ udpPrivate: value })}
        />
        <ListLine
          id="config-address"
          caption={t("configs.address")}
          value={draft.address}
          onChange={(address) => put({ address })}
          fault={address || (ipv6Error !== null ? failure(t, ipv6Error) : "")}
          after={
            <button
              type="button"
              onClick={() => void refreshIpv6()}
              disabled={pending || ipv6.isPending || read.isPending}
              title={ipv6Result === null ? t("configs.refreshIpv6") : ipv6Reason(t, ipv6Result.reason)}
              className={`shrink-0 whitespace-nowrap ${secondary}`}
            >
              {t(ipv6.isPending ? "configs.ipv6Checking" : "configs.refreshIpv6")}
            </button>
          }
          wide
        />
        <Flag
          id="config-nat"
          caption={t("configs.nat")}
          value={draft.nat}
          onChange={(value) => put({ nat: value })}
        />
        <InboundAccessFields id="config-inbound" value={draft.inboundAccess} legacy={draft.inbound}
          clients={allClients}
          onChange={(inboundAccess) => put({ inboundAccess })} />
        <Count
          id="config-services-port"
          caption={<AppCaption caption={t("configs.servicesPort")} what="services" />}
          value={draft.servicesPort}
          unset={String(draft.listenPort)}
          onChange={(value) => put({ servicesPort: value })}
          fault={services}
          note={
            draft.isEnabled && (
              <PortNote
                port={tcpLabel}
                state={tcp.data?.state}
                checking={tcp.isFetching}
                ahead={tcpAhead}
                able={able}
                manual={manual(t, reach, tcpLabel, "configs.portClosed")}
                owner={owner}
                staged={staged}
                onStage={setOpening}
              />
            )
          }
        />
        {socket && <FieldError>{socket}</FieldError>}
        {draft.isEnabled && (
          <TunnelFirewallAccess ufw={ufw} id={self} owner={owner} available={able} managed={opened} staged={staged} onStage={setOpening} />
        )}
      </Part>

      {proxy.length > 0 && <div className="text-sm text-alarm">{proxy}<RequestDetails error={error} code={faultOf} /></div>}

      <Part title={t("configs.clients")}>
        {self !== undefined && (
          <div className="sm:col-span-2">
            <div className="flex items-baseline justify-between gap-3">
              <span className={label}>{t("configs.members")}</span>
              {holds(user, scopes.manageClients) && (
                <Link to={`/clients/new?config=${self}`} className="text-sm text-brand-ink hover:text-brand-lit">
                  {t("configs.newClient")}
                </Link>
              )}
            </div>
            <div className="mt-1">
              <Links
                id="config-members"
                value={members.map((one) => one.key)}
                items={members}
                placeholder={t("clients.dash")}
              />
            </div>
          </div>
        )}
        <ListLine
          id="config-allowed"
          caption={t("configs.allowed")}
          value={draft.allowedIps}
          onChange={(allowedIps) => put({ allowedIps })}
          wide
        />
        <ListLine id="config-dns" caption={t("dnsPick.endpoint")} value={draft.dns} onChange={(dns) => put({ dns })} />
        <div className="hidden sm:block" />
        <DnsOutcome check={check.data} checking={check.isFetching} caption="dnsCheck.lineConfig" view="config">
          <DnsServerChoice mode={files} />
        </DnsOutcome>
        <Count id="config-mtu" caption={t("configs.mtu")} value={draft.mtu} onChange={(value) => put({ mtu: value })} />
        <Count
          id="config-keepalive"
          caption={t("configs.keepalive")}
          value={draft.keepalive}
          onChange={(value) => put({ keepalive: value })}
        />
        <Count
          id="config-online"
          caption={<Hinted caption={t("configs.offlineAfter")} text={t("configs.offlineAfterHint")} />}
          value={draft.offlineAfter}
          onChange={(value) => put({ offlineAfter: value })}
        />
        <ListLine
          id="config-blocked"
          caption={t("configs.blocked")}
          value={draft.blocked}
          onChange={(blocked) => put({ blocked })}
          wide
        />
      </Part>

      <Part title={t("configs.routing")}>
        <div className="sm:col-span-2">
          <span className={label}>{t("configs.rules")}</span>
          <div className="mt-1">
            <Links
              id="config-rules"
              value={(draft.rules ?? naming.map((one) => one.id)).map(String)}
              items={ruled}
              placeholder={t(mayRoute ? "clients.addRule" : "clients.dash")}
              fixed={lastOnes}
              onChange={mayRoute ? (keys) => put({ rules: keys.map(Number) }) : undefined}
            />
          </div>
        </div>
        {anywhere.length > 0 && (
          <div className="sm:col-span-2">
            <span className={label}>{t("configs.rulesForAll")}</span>
            <div className="mt-1 text-sm text-ink">
              <LinkLine items={ruleItems(anywhere)} />
            </div>
          </div>
        )}
      </Part>

      <Part title={t("configs.keys")}>
        <Line
          id="config-private"
          caption={t("configs.private")}
          value={draft.privateKey}
          onChange={(value) => put({ privateKey: value.trim() })}
          wide
        />
        <div className="sm:col-span-2 flex items-end gap-3">
          <div className="min-w-0 flex-1">
            <span className={label}>{t("configs.public")}</span>
            <div className={`mt-1 truncate ${field}`}>{shown}</div>
          </div>
          <button type="button" onClick={() => void pair()} disabled={keys.isPending} className={secondary}>
            {t("configs.newKeys")}
          </button>
        </div>

        <Line
          id="config-preshared"
          caption={t("configs.preshared")}
          value={draft.presharedKey}
          onChange={(value) => put({ presharedKey: value.trim() })}
          after={<Regenerate title={t("configs.generate")} disabled={shared.isPending} onClick={() => void secret()} />}
          wide
        />
      </Part>

      <Part title={t("configs.obfuscation")}>
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2 sm:col-span-2">
          <Switch
            id="config-amnezia"
            caption={t("configs.amnezia")}
            value={amnezia}
            onChange={protocol}
            disabled={pending || profile.isPending || (!amnezia && isPlainObfuscation(draft.obfuscation) && fresh.data === undefined)}
          />
          {!amnezia && <span className="text-xs text-alarm">{t("configs.plainWarning")}</span>}
        </div>
        {amnezia && <ObfuscationFields key={obfuscationRevision} id="config" cover={draft.obfuscation} onChange={twist} profile={profile} />}
        {!amnezia && isPlainObfuscation(draft.obfuscation) && fresh.error !== null && fresh.error !== undefined && (
          <div className="text-sm text-alarm sm:col-span-2"><ValidationMessage>{failure(t, fresh.error)}</ValidationMessage></div>
        )}
        {self !== undefined && twisted && (
          <div className="text-xs text-alarm sm:col-span-2">{t("configs.obfuscationWarning")}</div>
        )}
      </Part>

      {importable && (
        <Part title={t("configs.import")}>
          <div className="sm:col-span-2">
            <label className={label} htmlFor="config-file">
              {t("configs.paste")}
            </label>
            <textarea
              id="config-file"
              value={text}
              rows={5}
              onChange={(e) => setText(e.target.value)}
              className={`mt-1 font-mono text-xs ${field}`}
            />
          </div>
          <div className="sm:col-span-2 flex justify-end">
            <button
              type="button"
              onClick={() => void take()}
              disabled={read.isPending || profile.isPending || text.trim().length === 0}
              className={secondary}
            >
              {t("configs.read")}
            </button>
          </div>
          {read.error !== null && read.error !== undefined && (
            <div className="text-sm text-alarm sm:col-span-2"><ValidationMessage>{tunnelFault(t, read.error)}</ValidationMessage></div>
          )}
        </Part>
      )}

      <FormFooter removal={removal} leave={leave} busy={pending || read.isPending || profile.isPending} message={said} details={<RequestDetails error={error} code={faultOf} />}>
        <button type="button" onClick={onCancel} disabled={(!edited && text.length === 0) || pending || read.isPending} className={secondary}>
          {t("configs.cancel")}
        </button>
        <button type="button" onClick={save} disabled={!ready} className={primary}>
          {pending ? t("configs.busy") : t("configs.save")}
        </button>
      </FormFooter>

      {asking && (
        <KeepQuestion
          ports={previous}
          onCancel={() => setAsking(false)}
          onAnswer={(keep) => {
            setAsking(false)
            setSubmitted(applied)
            onSave(applied, { keep }, leave)
          }}
        />
      )}
    </div>
  )
}

function hostFault(t: Text, draft: ConfigDraft): string {
  if (draft.host.length > 255) {
    return t("error.badHost")
  }

  return draft.isEnabled && draft.host.trim().length === 0 ? t("error.hostNeeded") : ""
}

function addressFault(t: Text, address: string[]): string {
  if (address.length === 0 || address.some((one) => span(one) === null)) {
    return t("error.badAddress")
  }

  return ""
}

function ipv6Reason(t: Text, reason: string): string {
  const keys: Record<string, TextKey> = {
    available: "configs.ipv6Available",
    "no-route": "configs.ipv6NoRoute",
    "no-source": "configs.ipv6NoSource",
    unreachable: "configs.ipv6Unreachable",
    "uplink-mismatch": "configs.ipv6UplinkMismatch",
    "probe-failed": "configs.ipv6ProbeFailed",
    unsupported: "configs.ipv6Unsupported",
  }
  return t(keys[reason] ?? "configs.ipv6ProbeFailed")
}
