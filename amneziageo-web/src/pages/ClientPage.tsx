import { ClientRemove } from "@/pages/ClientRemove"
import { Navigate, Outlet, useLocation, useNavigate, useOutletContext, useParams, useSearchParams } from "react-router-dom"
import { draftOf, useAddClient, useChangeClient, useClientDraft, useClients } from "@/api/clients"
import type { Client } from "@/api/clients"
import { downedOf } from "@/api/configs"
import { scopes } from "@/api/scopes"
import { ClientInfo } from "@/components/ClientInfo"
import { ClientConfig } from "@/components/ClientConfig"
import { ClientLimits } from "@/components/ClientLimits"
import { ClientForm } from "@/components/ClientForm"
import { PendingConfigChange } from "@/components/PendingConfigChange"
import { Tabs } from "@/components/Tabs"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { useSpot } from "@/store/spots"

export function NewClient() {
  const t = useText()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const draft = useClientDraft()
  const add = useAddClient()
  const [revision, restart] = useEditorRevision()
  const asked = Number(params.get("config") ?? 0)
  const back = useSpot("/clients")

  useTail([{ label: t("clients.newTitle") }])

  if (draft.data === undefined) {
    return <div className="mt-4 text-sm text-muted">{t("clients.busy")}</div>
  }

  const start = draftOf(draft.data)

  return (
    <ClientForm
      start={{ ...start, name: "", configId: asked > 0 ? asked : start.configId, address: [] }}
      pending={add.isPending}
      error={add.error}
      key={revision}
      onSave={(draft, leave) =>
        void add.mutateAsync(draft).then((made) => leave(() => navigate(`/clients/${made.id}/settings`, { replace: true }))).catch((error: unknown) => {
          const saved = downedOf(error)
          if (saved?.error === "inbound-access-not-applied") {
            leave(() => navigate(`/clients/${saved.id}/settings`, { replace: true, state: { inboundFault: true } }))
          }
        })
      }
      onCancel={() => { add.reset(); restart() }}
      onClose={() => navigate(back)}
    />
  )
}

export function ClientView() {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const { clientId } = useParams()
  const clients = useClients()
  const location = useLocation()
  const back = useSpot("/clients")
  const held = (clients.data ?? []).find((one) => one.id === Number(clientId))

  useTail(held === undefined ? [] : [{ label: held.name }])

  if (held === undefined) {
    return clients.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("clients.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  const tabs = [{ to: `/clients/${held.id}/info`, label: t("tab.info") }]
  if (holds(user, scopes.manageClients)) {
    tabs.push({ to: `/clients/${held.id}/export`, label: t("tab.export") })
    tabs.push({ to: `/clients/${held.id}/settings`, label: t("tab.settings") })
  }

  return (
    <>
      <Tabs items={tabs} />
      {holds(user, scopes.manageInterfaces) && <PendingConfigChange id={held.configId} />}
      {!location.pathname.replace(/\/+$/, "").endsWith("/info") && <ClientLimits key={held.id} one={held} editable={holds(user, scopes.manageClients)} />}
      <Outlet context={held} />
    </>
  )
}

export function ClientStart() {
  const user = useAppSelector((s) => s.auth.user)

  return <Navigate to={holds(user, scopes.manageClients) ? "export" : "info"} replace />
}

export function ClientInformation() {
  const held = useOutletContext<Client>()

  return <ClientInfo key={held.id} id={held.id} />
}

export function ClientExport() {
  const user = useAppSelector((s) => s.auth.user)
  const held = useOutletContext<Client>()

  return (
    <div className="mt-4">
      <ClientConfig id={held.id} editable={holds(user, scopes.manageClients)} />
    </div>
  )
}

export function ClientSettings() {
  const navigate = useNavigate()
  const accessFault = (useLocation().state as { inboundFault?: boolean } | null)?.inboundFault === true
  const held = useOutletContext<Client>()
  const change = useChangeClient()
  const [revision, restart] = useEditorRevision()
  const back = useSpot("/clients")

  return (
    <ClientForm
      key={`${held.id}:${revision}`}
      start={draftOf(held)}
      self={held.id}
      pending={change.isPending}
      error={change.error}
      accessFault={accessFault && revision === 0}
      onSave={(draft, leave) =>
        void change.mutateAsync({ id: held.id, draft }).then(() => {
          if (accessFault) {
            leave(() => navigate(`/clients/${held.id}/settings`, { replace: true, state: null }))
          }
          restart()
        }).catch(() => undefined)
      }
      onCancel={() => { change.reset(); restart() }}
      onClose={() => navigate(back)}
      removal={(controls) => <ClientRemove {...controls} held={held} back={back} />}
    />
  )
}
