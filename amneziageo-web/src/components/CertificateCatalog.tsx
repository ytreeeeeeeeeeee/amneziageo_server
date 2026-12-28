import { RequestProblem } from "@/components/RequestProblem"
import { useState } from "react"
import type { ReactNode } from "react"
import axios from "axios"
import { complaint } from "@/api/auth"
import { useCatalogCertificate, useCertificateCatalog, useChangeCertificateCatalog, useDownloadCatalogCertificate } from "@/api/certificates"
import type { CatalogCertificate, CatalogChange, CertificateBinding } from "@/api/certificates"
import { useEmbedded } from "@/api/components"
import { useFailure } from "@/api/failure"
import { useServices } from "@/api/overview"
import type { ServiceHealth } from "@/api/overview"
import { Dialog } from "@/components/Dialog"
import { CertificateMetadata } from "@/components/PanelCertificateInfo"
import { serviceInstalled, serviceTitle } from "@/components/serviceWords"
import { Count, Line, ListLine, Part, Pick } from "@/components/fields"
import { danger, primary, secondary, tool, toolRisky } from "@/components/styles"
import { useText } from "@/i18n"
import type { Text, TextKey } from "@/i18n"

type Editor =
  | { kind: "files"; item?: CatalogCertificate }
  | { kind: "issue" }
  | { kind: "details"; item: CatalogCertificate }
  | { kind: "delete"; item: CatalogCertificate }
  | { kind: "bind"; binding?: CertificateBinding }
  | { kind: "unbind"; binding: CertificateBinding }

type Save = (change: CatalogChange) => void

export function CertificateCatalog({ panelPort }: { panelPort: number }) {
  const t = useText()
  const catalog = useCertificateCatalog()
  const failure = useFailure(catalog)
  const change = useChangeCertificateCatalog()
  const [editor, edit] = useState<Editor | null>(null)
  const certificates = catalog.data?.certificates ?? []
  const bindings = catalog.data?.bindings ?? []
  const names = new Map(certificates.map(one => [one.id, one.name]))
  const conflicts = axios.isAxiosError<{ bindings?: CertificateBinding[] }>(change.error)
    ? change.error.response?.data?.bindings ?? []
    : []

  function open(next: Editor) {
    change.reset()
    edit(next)
  }

  function close() {
    if (!change.isPending) {
      edit(null)
    }
  }

  function save(request: CatalogChange) {
    change.mutate(request, { onSuccess: () => edit(null) })
  }

  return (
    <>
      <Part title={t("certificate.catalog")}>
        <div className="flex flex-wrap gap-2 sm:col-span-2">
          <button type="button" className={tool} onClick={() => open({ kind: "files" })}>{t("certificate.addFiles")}</button>
          <button type="button" className={tool} onClick={() => open({ kind: "issue" })}>{t("certificate.issue")}</button>
        </div>
        {failure !== null && <p className="text-sm text-alarm sm:col-span-2" role="alert"><RequestProblem error={failure} /></p>}
        {catalog.isPending && <p className="text-sm text-muted sm:col-span-2">{t("page.loading")}</p>}
        {catalog.isSuccess && certificates.length === 0 && <p className="text-sm text-muted sm:col-span-2">{t("certificate.emptyCatalog")}</p>}
        {certificates.length > 0 && (
          <ul className="divide-y divide-line border-t border-line sm:col-span-2">
            {certificates.map(item => (
              <li key={item.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <div className="min-w-0">
                  <div className="break-all font-medium text-ink">{item.name}</div>
                  <div className="break-all text-xs text-muted">{item.chainPath}</div>
                </div>
                <div className="flex flex-wrap gap-2">
                  <button type="button" className={tool} onClick={() => open({ kind: "details", item })}>{t("certificate.details")}</button>
                  <button type="button" className={tool} onClick={() => open({ kind: "files", item })}>{t("certificate.replaceFiles")}</button>
                  <button type="button" className={toolRisky} onClick={() => open({ kind: "delete", item })}>{t("certificate.remove")}</button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Part>

      <Part title={t("certificate.bindings")}>
        <div className="sm:col-span-2">
          <button type="button" className={tool} disabled={certificates.length === 0}
            onClick={() => open({ kind: "bind" })}>{t("certificate.addBinding")}</button>
        </div>
        {catalog.isSuccess && bindings.length === 0 && <p className="text-sm text-muted sm:col-span-2">{t("certificate.emptyBindings")}</p>}
        {bindings.length > 0 && (
          <ul className="divide-y divide-line border-t border-line sm:col-span-2">
            {bindings.map(binding => (
              <li key={bindingKey(binding)} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <BindingLine binding={binding} names={names} />
                <div className="flex flex-wrap gap-2">
                  <button type="button" className={tool} onClick={() => open({ kind: "bind", binding })}>{t("certificate.changeBinding")}</button>
                  <button type="button" className={toolRisky} onClick={() => open({ kind: "unbind", binding })}>{t("certificate.unbind")}</button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Part>

      {editor?.kind === "details" && <CertificateDetailsDialog item={editor.item} close={close} />}
      {editor !== null && editor.kind !== "details" && (
        <CatalogDialog editor={editor} certificates={certificates} bindings={bindings} names={names} panelPort={panelPort}
          pending={change.isPending} failure={change.isError ? t(complaint(change.error)) : ""} conflicts={conflicts} close={close} save={save} />
      )}
    </>
  )
}

function CatalogDialog({ editor, certificates, bindings, names, panelPort, pending, failure, conflicts, close, save }: {
  editor: Exclude<Editor, { kind: "details" }>
  certificates: CatalogCertificate[]
  bindings: CertificateBinding[]
  names: Map<number, string>
  panelPort: number
  pending: boolean
  failure: string
  conflicts: CertificateBinding[]
  close: () => void
  save: Save
}) {
  const t = useText()
  const failureText = failure && <p role="alert" className="text-sm text-alarm">{failure}</p>
  const problem = (
    <>
      {failureText}
      {conflicts.length > 0 && (
        <ul className="space-y-2">
          {conflicts.map(binding => <li key={bindingKey(binding)}><BindingLine binding={binding} names={names} /></li>)}
        </ul>
      )}
    </>
  )
  if (editor.kind === "files" || editor.kind === "issue") {
    return <CertificateForm editor={editor} pending={pending} problem={problem} close={close} save={save} />
  }

  if (editor.kind === "bind") {
    return <BindingForm binding={editor.binding} certificates={certificates} panelPort={panelPort} pending={pending}
      problem={problem} close={close} save={save} />
  }

  if (editor.kind === "unbind") {
    return (
      <FormDialog title="certificate.removeBinding" action="certificate.unbind" risky pending={pending} problem={problem}
        close={close} submit={() => save({ kind: "unbind", binding: editor.binding })}>
        <BindingLine binding={editor.binding} names={names} />
      </FormDialog>
    )
  }

  const used = bindings.filter(binding => binding.certificateId === editor.item.id)
  return (
    <FormDialog title="certificate.removeCertificate" action="certificate.remove" risky pending={pending} problem={problem}
      disabled={used.length > 0} close={close} submit={() => save({ kind: "delete", id: editor.item.id })}>
      <p className="break-all font-medium text-ink">{editor.item.name}</p>
      {used.length > 0 && (
        <>
          <p className="text-alarm">{t("certificate.inUse")}</p>
          <ul className="space-y-2">
            {used.map(binding => <li key={bindingKey(binding)}><BindingLine binding={binding} names={names} /></li>)}
          </ul>
        </>
      )}
    </FormDialog>
  )
}

function CertificateForm({ editor, pending, problem, close, save }: {
  editor: Extract<Editor, { kind: "files" | "issue" }>
  pending: boolean
  problem: ReactNode
  close: () => void
  save: Save
}) {
  const t = useText()
  const item = editor.kind === "files" ? editor.item : undefined
  const [name, setName] = useState(item?.name ?? "")
  const [chainPath, setChainPath] = useState(item?.chainPath ?? "")
  const [keyPath, setKeyPath] = useState("")
  const [identities, setIdentities] = useState<string[]>([])
  const [days, setDays] = useState(365)
  const issue = editor.kind === "issue"
  const title = issue ? "certificate.issue" : item ? "certificate.replaceFiles" : "certificate.addFiles"

  function submit() {
    if (issue) {
      save({ kind: "issue", name, identities, days })
      return
    }

    save({ kind: "files", id: item?.id, name, chainPath, keyPath })
  }

  return (
    <FormDialog title={title} action={issue ? "certificate.issueAction" : "settings.save"} pending={pending}
      disabled={!name.trim() || (issue ? identities.length === 0 || !Number.isInteger(days) || days < 1 : !chainPath.trim())}
      problem={problem} close={close} submit={submit}>
      <Line id="catalog-name" caption={t("certificate.name")} value={name} onChange={setName} />
      {issue ? (
        <>
          <ListLine id="catalog-identities" caption={t("certificate.identities")} value={identities} onChange={setIdentities} />
          <Count id="catalog-days" caption={t("certificate.days")} value={days} onChange={setDays} />
        </>
      ) : (
        <>
          <Line id="catalog-chain" caption={t("certificate.chainPath")} value={chainPath} onChange={setChainPath} />
          <Line id="catalog-key" caption={t("certificate.keyPath")} value={keyPath} onChange={setKeyPath}
            placeholder={t("certificate.combined")} />
        </>
      )}
    </FormDialog>
  )
}

function BindingForm({ binding, certificates, panelPort, pending, problem, close, save }: {
  binding?: CertificateBinding
  certificates: CatalogCertificate[]
  panelPort: number
  pending: boolean
  problem: ReactNode
  close: () => void
  save: Save
}) {
  const t = useText()
  const [id, setId] = useState(binding?.certificateId ?? certificates[0]?.id ?? 0)
  const [transport, setTransport] = useState<CertificateBinding["transport"]>(binding?.transport ?? "tcp")
  const [address, setAddress] = useState(binding?.address ?? "*")
  const [port, setPort] = useState(binding?.port ?? panelPort)
  const [serverName, setServerName] = useState(binding?.serverName ?? "")
  const [service, setService] = useState("")
  const report = useServices(binding === undefined)
  const embedded = useEmbedded()
  const listeners = (report.data?.services ?? []).filter(one => serviceInstalled(one.kind, embedded))
  const suggestions = listenerSuggestions(listeners, panelPort, t)

  function pickService(value: string) {
    setService(value)
    const pick = suggestions.find(one => one.key === value)
    if (pick) {
      setTransport(pick.transport)
      setPort(pick.port)
    }
  }

  return (
    <FormDialog title={binding ? "certificate.changeBinding" : "certificate.addBinding"} action="settings.save"
      pending={pending} problem={problem} disabled={id < 1 || !Number.isInteger(port) || port < 1 || port > 65535}
      close={close} submit={() => save({
        kind: "bind",
        binding: { certificateId: id, transport, address, port, serverName },
        expectedCertificateId: binding?.certificateId,
      })}>
      <Pick id="binding-certificate" caption={t("certificate.entry")} value={String(id)} onChange={value => setId(Number(value))}>
        {certificates.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
      </Pick>
      {binding === undefined && suggestions.length > 0 && (
        <Pick id="binding-service" caption={t("certificate.service")} value={service} onChange={pickService}>
          <option value="">{t("certificate.manualListener")}</option>
          {suggestions.map(one => <option key={one.key} value={one.key}>{one.title}</option>)}
        </Pick>
      )}
      <fieldset disabled={binding !== undefined} className="grid gap-3 sm:grid-cols-2">
        <Pick id="binding-transport" caption={t("certificate.transport")} value={transport}
          onChange={value => {
            setService("")
            setTransport(value === "quic" ? "quic" : "tcp")
          }}>
          <option value="tcp">TCP</option>
          <option value="quic">QUIC</option>
        </Pick>
        <Count id="binding-port" caption={t("certificate.port")} value={port} onChange={value => {
          setService("")
          setPort(value)
        }} />
        <Line id="binding-address" caption={t("certificate.listenAddress")} value={address} onChange={setAddress} />
        <Line id="binding-sni" caption="SNI" value={serverName} onChange={setServerName} placeholder={t("certificate.defaultBinding")} />
      </fieldset>
    </FormDialog>
  )
}

interface ListenerSuggestion {
  key: string
  title: string
  transport: CertificateBinding["transport"]
  port: number
}

function listenerSuggestions(services: ServiceHealth[], panelPort: number, t: Text): ListenerSuggestion[] {
  const suggestions: ListenerSuggestion[] = panelPort > 0
    ? [{ key: "panel", title: `${t("services.panel")} · TCP ${panelPort}`, transport: "tcp", port: panelPort }]
    : []
  for (const service of services) {
    if (!["endpoint", "subscription", "updates", "proxy"].includes(service.kind)) {
      continue
    }

    for (const { protocol, port } of service.ports) {
      const transport = protocol === "tcp" ? "tcp" : protocol === "udp" && service.kind === "proxy" ? "quic" : null
      if (transport !== null && port > 0) {
        suggestions.push({
          key: JSON.stringify([service.kind, service.proxyId ?? service.name, transport, port]),
          title: `${serviceTitle(service, t)} · ${transport.toUpperCase()} ${port}`,
          transport,
          port,
        })
      }
    }
  }

  return suggestions
}

function FormDialog({ title, action, risky = false, pending, disabled = false, problem, children, close, submit }: {
  title: TextKey
  action: TextKey
  risky?: boolean
  pending: boolean
  disabled?: boolean
  problem: ReactNode
  children: ReactNode
  close: () => void
  submit: () => void
}) {
  const t = useText()
  return (
    <Dialog title={t(title)} onClose={close} actions={
      <>
        <button type="button" className={secondary} disabled={pending} onClick={close}>{t("settings.cancel")}</button>
        <button type="submit" form="certificate-catalog-form" className={risky ? danger : primary}
          disabled={pending || disabled}>{t(pending ? "certificate.applying" : action)}</button>
      </>
    }>
      <form id="certificate-catalog-form" onSubmit={event => {
        event.preventDefault()
        if (!pending && !disabled) {
          submit()
        }
      }}>
        <fieldset disabled={pending} className="grid max-h-[60vh] gap-3 overflow-y-auto">{children}{problem}</fieldset>
      </form>
    </Dialog>
  )
}

function CertificateDetailsDialog({ item, close }: { item: CatalogCertificate; close: () => void }) {
  const t = useText()
  const details = useCatalogCertificate(item.id)
  const download = useDownloadCatalogCertificate(item.id)
  const failure = useFailure(details)
  const leaf = details.data?.certificates[0]

  return (
    <Dialog title={item.name} onClose={close} actions={
      <button type="button" className={secondary} onClick={close}>{t("certificate.close")}</button>
    }>
      {failure !== null && <p className="text-sm text-alarm" role="alert"><RequestProblem error={failure} /></p>}
      {details.isPending && <p className="text-sm text-muted">{t("page.loading")}</p>}
      {leaf && (
        <>
          <div className="grid max-h-[45vh] gap-3 overflow-y-auto sm:grid-cols-2">
            <CertificateMetadata certificate={leaf} id="catalog-leaf" />
          </div>
          <div className="mt-3 flex flex-wrap gap-2">
            <button type="button" className={tool} disabled={download.isPending}
              onClick={() => download.mutate(false)}>{t("certificate.downloadLeaf")}</button>
            <button type="button" className={tool} disabled={download.isPending}
              onClick={() => download.mutate(true)}>{t("certificate.downloadChain")}</button>
          </div>
        </>
      )}
      {download.isError && <p className="text-sm text-alarm" role="alert"><RequestProblem error={download.error} /></p>}
    </Dialog>
  )
}

function BindingLine({ binding, names }: { binding: CertificateBinding; names: Map<number, string> }) {
  const t = useText()
  const address = binding.address.includes(":") ? `[${binding.address}]` : binding.address

  return (
    <div className="min-w-0 break-words">
      <div className="text-sm font-medium text-ink">{names.get(binding.certificateId) ?? binding.certificateId}</div>
      <div className="text-xs text-muted">
        {binding.transport.toUpperCase()} {address}:{binding.port} · {binding.serverName || t("certificate.defaultBinding")}
      </div>
    </div>
  )
}

function bindingKey(binding: CertificateBinding) {
  return JSON.stringify([binding.transport, binding.address, binding.port, binding.serverName])
}
