import { ConfirmRemoval, FormFooter } from "@/components/FormFooter"
import { RequestProblem } from "@/components/RequestProblem"
import { useRef, useState } from "react"
import { Link, useNavigate, useParams } from "react-router-dom"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { complaint } from "@/api/auth"
import {
  checkFederationPeer, peerKey, removeFederationPeer, summaryKey, useFederationPeers, useFederationRoles,
} from "@/api/federation"
import type { FederationPeer, FederationRole } from "@/api/federation"
import { scopes } from "@/api/scopes"
import { useTail } from "@/components/crumbs"
import { Dialog } from "@/components/Dialog"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import { sectionTitle } from "@/components/peerDraft"
import { usePeerEditor } from "@/components/usePeerEditor"
import { FederationPolicyCard } from "@/components/FederationPolicyCard"
import { FederationRecoveryCard } from "@/components/FederationRecoveryCard"
import { FederationReplicationCard, ReplicaLinks } from "@/components/FederationReplicationCard"
import { federationDirections, federationLinkState, federationRoles } from "@/components/federationWords"
import { PeerFields, PeerRow } from "@/components/FederationServiceResult"
import { copyText } from "@/qr"
import { selectText } from "@/select"
import { Glyph } from "@/components/Glyph"
import { card, primary, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { LinkStatus, OpenPanel } from "@/components/ServerEntry"
import { useServerEntry } from "@/components/useServerEntry"

const originLabels = {
  subscriptions: "tab.subscriptions", amnezia: "routing.linkedServers", proxy: "proxies.title", updates: "info.updates",
} as const

export function FederationPeerPage() {
  const t = useText()
  const { back, role, settings } = useServerEntry()
  const { serverId } = useParams()
  const peers = useFederationPeers()
  const peer = peers.data?.find((item) => item.serverId === serverId)
  const selected = role ?? (!settings && peer?.roles.some((item) => item.role === "amnezia") ? "amnezia" : undefined)
  const hostname = peer && URL.canParse(peer.address) ? new URL(peer.address).hostname : t("federation.title")
  useTail([{
    label: hostname,
    ...(selected ? { heading: t(federationRoles[selected]), parent: { label: t(originLabels[selected]), to: back } } : {}),
  }])

  if (peer === undefined || selected && !peer.roles.some((item) => item.role === selected)) {
    return <div className="mt-4 space-y-4">
      <div role="status" className="text-sm text-muted">
        {t(peers.isPending ? "apiTokens.loading" : peers.error ? complaint(peers.error) : "federation.peerMissing")}
      </div>
      <Link to={back} className={secondary}>{t("action.backToList")}</Link>
    </div>
  }

  return <PeerDetails key={peer.serverId + peer.pairedAt + selected} peer={peer} back={back} selected={selected} />
}

function PeerDetails({ peer, back, selected }: { peer: FederationPeer, back: string, selected?: FederationRole }) {
  const t = useText()
  const language = useLanguage()
  const canShare = holds(useAppSelector((state) => state.auth.user), scopes.manageClients)
  const navigate = useNavigate()
  const cache = useQueryClient()
  const installed = useFederationRoles().data ?? []
  const { serverId, pairedAt, link } = peer
  const state = federationLinkState(peer)
  const checkPending = useRef(false)
  const change = useMutation({
    mutationFn: async (action: "remove" | "check") => {
      if (action === "remove") {
        await removeFederationPeer(serverId, pairedAt)
        return null
      }
      return checkFederationPeer(serverId)
    },
    onSuccess: async (updated) => {
      await cache.cancelQueries({ queryKey: peerKey })
      cache.setQueryData<FederationPeer[]>(peerKey, (previous) =>
        previous?.flatMap((item) => item.serverId === serverId && item.pairedAt === pairedAt ? updated ?? [] : item))
      if (updated !== null) {
        void cache.invalidateQueries({ queryKey: ["federation", "recovery", serverId] })
      } else {
        cache.removeQueries({ queryKey: ["federation", "replication", serverId] })
        cache.removeQueries({ queryKey: ["federation", "recovery", serverId] })
        navigate(back, { replace: true })
      }
    },
    onSettled: () => {
      checkPending.current = false
      void cache.invalidateQueries({ queryKey: peerKey })
      void cache.invalidateQueries({ queryKey: summaryKey })
    },
  })
  const mayExchange = state.allowed && peer.exchange?.enabled
  const services = peer.roles.filter((item) => !selected || item.role === selected)
  const policy = peer.exchange?.enabled && state.canEnable ? peer.policy : undefined

  const editor = usePeerEditor(peer, services, installed, policy, canShare && !!mayExchange)
  const pending = change.isPending || !!editor.saving
  const isChecking = change.isPending && change.variables === "check"
  const { prompt } = useEditorExit(editor.dirty, !!editor.saving)
  const { failure, grants, trustChanges } = editor
  const subscriptions = editor.sections.filter((section) => section.role === "subscriptions")

  function check() {
    if (pending || checkPending.current || !state.canCheck) { return }
    checkPending.current = true
    change.mutate("check")
  }

  return <div className="mt-4 flex min-w-0 flex-col gap-4">
    <EditorClose onClose={() => navigate(back)} pending={pending} />
    <article className={`@container divide-y divide-line ${card}`}>
      <PeerRow title={t("clientInfo.connection")} icon="server">
        <Address address={peer.address} />
        {change.variables === "check" && change.error && <p role="alert" className="text-sm text-alarm"><RequestProblem error={change.error} /></p>}
        <PeerFields>
          <div>
            <div className="flex min-h-5 flex-wrap items-center justify-between gap-x-2 text-xs text-muted">
              {t("apiTokens.state")}
              <button type="button" className="-my-1 inline-flex min-h-7 items-center gap-1 font-medium text-brand-ink enabled:hover:underline disabled:opacity-60"
                aria-label={t("clientUpdates.check")} aria-busy={isChecking} disabled={pending || !state.canCheck} onClick={check}>
                <Glyph name="refresh" className={`size-3.5 ${isChecking ? "motion-safe:animate-spin" : ""}`} />
                {t(isChecking ? "clientUpdates.checking" : "clientUpdates.check")}
              </button>
            </div>
            <div className="mt-1 flex items-center gap-2 font-medium" role="status">
              {state.color === "text-good" && <span className="size-2 shrink-0 rounded-full bg-good" />}
              <LinkStatus peer={peer} />
            </div>
          </div>
          {link && <div>
            <div className="flex min-h-5 items-center text-xs text-muted">{t("federation.lastCheck")}</div>
            <div className="mt-1 font-medium tabular-nums">
              {link.checkedAt ? new Date(link.checkedAt).toLocaleString(language) : t("federation.noExchangeDate")}
            </div>
          </div>}
          <div>
            <div className="flex min-h-5 items-center text-xs text-muted">{t("federation.pairedAt")}</div>
            <div className="mt-1 font-medium tabular-nums">{new Date(peer.pairedAt).toLocaleString(language)}</div>
          </div>
        </PeerFields>
      </PeerRow>
      {!policy && <section className="p-4">
        <h2 className="mb-1 text-sm font-semibold text-ink">{t("federation.roles")}</h2>
        <ul className="divide-y divide-line">
          {services.map((one) => <li className="flex flex-wrap justify-between gap-2 py-2 text-sm" key={one.role}>
            <span className="font-medium text-ink">{t(federationRoles[one.role])}</span>
            <span className="text-muted">{t(federationDirections[one.direction])}</span>
          </li>)}
        </ul>
      </section>}
      {policy && editor.edit && <FederationPolicyCard peer={peer} edit={editor.edit} services={services}
        canShare={canShare} locked={pending || editor.stale} setDraft={editor.setPolicy} />}
    </article>
    {canShare && window.location.protocol === "https:" && mayExchange &&
      peer.policy?.roles.some((one) => (!selected || one.role === selected) && installed.includes(one.role) && one.own && one.allowRecovery && one.receiveReplicas) &&
      <FederationRecoveryCard serverId={serverId} role={selected === "amnezia" || selected === "subscriptions" ? selected : undefined} />}
    {editor.sections.filter((section) => section.role !== "subscriptions" || section === subscriptions[0]).map((section) => <FederationReplicationCard
      key={section.role + section.view} {...section}
      own={!!editor.edit?.roles.find((one) => one.role === section.role)?.own}
      companion={section.role === "subscriptions" ? subscriptions[1] : undefined}
      pending={pending || editor.stale} setDraft={editor.update} />)}
    <FormFooter removeLabel="federation.remove" busy={pending || editor.dirty}
      removal={({ cancel }) => <ConfirmRemoval title={t("federation.confirmRemove")}
        mutation={{ ...change, error: change.variables === "remove" ? change.error : null }}
        disabled={editor.dirty || !!editor.saving} target="remove"
        onCancel={() => { change.reset(); cancel() }}>
        <p className="break-all">{peer.address}</p>
        {peer.roles.length > 1 && <p>{t("federation.removeAll")}</p>}
      </ConfirmRemoval>}
      message={!editor.saving && (editor.stale || editor.issue || failure) ? [
        failure?.partial && t("federation.partialSave"),
        failure?.section && t(sectionTitle(failure.section)),
        t(editor.stale ? "federation.policyChanged" : editor.issue ?? complaint(failure?.error)),
      ].filter(Boolean).join(" ") : undefined}>
      {(policy || editor.dirty) && <>
        <button type="button" className={secondary} disabled={pending || !editor.dirty}
          onClick={editor.reset}>{t("apiTokens.cancel")}</button>
        <button type="button" className={`flex items-center gap-2 ${primary}`} disabled={pending || !editor.canSave}
          onClick={() => trustChanges.length || grants.length ? editor.setConfirm(true) : void editor.save()}>
          {editor.saving && <Glyph name="refresh" className="size-4 motion-safe:animate-spin" />}
          {t(editor.saving === "replicas" ? "federation.savingReplicas" : editor.saving ? "federation.savingPolicy" : "outbounds.save")}
        </button>
      </>}
    </FormFooter>
    {prompt}
    {editor.confirm && <ConfirmChanges editor={editor} address={peer.address} />}
    {!editor.saving && editor.created.length > 0 && <ReplicaLinks created={editor.created} onClose={() => editor.setCreated([])} />}
  </div>
}

function ConfirmChanges({ editor, address }: { editor: ReturnType<typeof usePeerEditor>; address: string }) {
  const t = useText()
  const { grants, trustChanges } = editor
  const title = !grants.length ? "federation.confirmTrust" : grants.length > 1 || trustChanges.length
    ? "federation.saveChanges" : grants[0].view === "public" ? "federation.confirmPublicReplicas" : "federation.confirmReplicas"
  return <Dialog title={t(title)} onClose={() => editor.setConfirm(false)} actions={<>
    <button type="button" className={secondary} onClick={() => editor.setConfirm(false)}>{t("apiTokens.cancel")}</button>
    <button type="button" className={primary} disabled={!editor.canSave} onClick={() => void editor.save()}>
      {t(grants.length ? "federation.shareConfigs" : "outbounds.save")}
    </button>
  </>}>
    <div className="max-h-[55vh] space-y-3 overflow-y-auto">
      <p className="break-all">{address}</p>
      {trustChanges.map((one) => <div key={one.role}>
        <p className="font-medium">{t(federationRoles[one.role])}</p>
        <p>{t(one.own ? "federation.trustAllowsKeys" : "federation.trustRevokesGrants")}</p>
      </div>)}
      {grants.map((one) => <div key={one.role + one.view}>
        <p className="font-medium">{t(sectionTitle(one))}</p>
        <p>{t(one.view === "public" ? "federation.replicaPublicFields" : "federation.replicaSecrets")}</p>
        {one.groups.some((group) => group.grantId === null) && <p>{t("federation.replicaGroupScope")}</p>}
        {one.role === "subscriptions" && (one.expectedClientIds.some((id) => !one.clientIds.includes(id)) ||
          one.expectedGroupIds.some((id) => !one.groups.some((group) => group.grantId === id))) &&
          <p>{t("federation.treeRevoke")}</p>}
      </div>)}
    </div>
  </Dialog>
}

function Address({ address }: { address: string }) {
  const t = useText()
  const ref = useRef<HTMLSpanElement>(null)
  const [copied, setCopied] = useState(false)

  async function copy() {
    const ok = await copyText(address)
    setCopied(ok)
    if (!ok && ref.current) { selectText(ref.current) }
  }

  return <div className="mb-5 flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
    <div className="flex min-w-0 items-center gap-2 text-sm font-medium text-ink">
      <span className="wrap-anywhere" ref={ref}>{address}</span>
      <button type="button" className="shrink-0 p-1 text-muted hover:text-brand-ink" onClick={() => void copy()}
        aria-label={t(copied ? "apiTokens.copied" : "apiTokens.copy")} title={t(copied ? "apiTokens.copied" : "apiTokens.copy")}>
        <svg viewBox="0 0 24 24" className="size-4" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden>
          {copied ? <path className="text-good" d="m5 12 4 4L19 6" /> : <>
            <rect x="8.5" y="8.5" width="11" height="11" rx="2" />
            <path d="M15.5 8.5V6.5a2 2 0 0 0-2-2h-7a2 2 0 0 0-2 2v7a2 2 0 0 0 2 2h2" />
          </>}
        </svg>
      </button>
    </div>
    <OpenPanel address={address} />
  </div>
}
