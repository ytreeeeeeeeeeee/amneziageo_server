import { FormFooter } from "@/components/FormFooter"
import { RequestProblem } from "@/components/RequestProblem"
import { useState } from "react"
import type { FormEvent } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { Link, useNavigate } from "react-router-dom"
import { applyInvitation, inspectInvitation, peerKey, useFederationRoles } from "@/api/federation"
import type { FederationPeer, InvitationPreview, RoleDirection } from "@/api/federation"
import { useTail } from "@/components/crumbs"
import { federationPeerPath } from "@/components/federationWords"
import { FederationRoleFields, LocalServerAddress } from "@/components/FederationRoleFields"
import { card, field, label, primary, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import { useServerEntry } from "@/components/useServerEntry"

export function FederationApply() {
  const t = useText()
  const language = useLanguage()
  const { back, role, settings } = useServerEntry()
  const navigate = useNavigate()
  const cache = useQueryClient()
  const available = useFederationRoles()
  const [invitation, setInvitation] = useState("")
  const [address, setAddress] = useState(document.baseURI)
  const [choice, setRoles] = useState<RoleDirection[] | null>(null)
  const [preview, setPreview] = useState<InvitationPreview | null>(null)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const offered: RoleDirection[] = preview?.roles.flatMap((one): RoleDirection[] => {
    if (available.data?.includes(one.role)) { return [one] }
    return one.direction === "send" ? [] : [{ ...one, direction: "receive" }]
  }) ?? []
  const roles = choice ?? offered.filter((item) => item.role === role)
  const selected = roles.filter((one) => offered.some((item) =>
    item.role === one.role && (item.direction === "both" || one.direction === item.direction)))
  useTail([{ label: t("federation.applyInvitation") }])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || invitation.trim() === "" || (preview !== null && (selected.length === 0 || !available.isSuccess))) { return }
    setPending(true)
    setError(null)
    try {
      if (preview === null) {
        setPreview(await inspectInvitation(invitation.trim()))
      } else {
        const peer = await applyInvitation(invitation.trim(), address.trim(), selected)
        await cache.cancelQueries({ queryKey: peerKey })
        cache.setQueryData<FederationPeer[]>(peerKey, (previous) =>
          [...(previous ?? []).filter((item) => item.serverId !== peer.serverId), peer])
        void cache.invalidateQueries({ queryKey: peerKey })
        navigate(settings ? `/settings/servers/peers/${encodeURIComponent(peer.serverId)}${role ? `?role=${role}` : ""}` : federationPeerPath(peer.serverId), { replace: true })
      }
    } catch (failure) {
      setError(failure)
    } finally {
      setPending(false)
    }
  }

  return <form className="mt-4 flex min-w-0 flex-col gap-4" onSubmit={(event) => void submit(event)} aria-busy={pending}>
    {preview === null ? (
      <div className={`space-y-2 p-4 ${card}`}>
        <label htmlFor="federation-invitation" className={label}>{t("federation.invitation")}</label>
        <textarea id="federation-invitation" required rows={4} maxLength={8192} disabled={pending}
          value={invitation} onChange={(event) => setInvitation(event.target.value)} className={`font-mono ${field}`}
          spellCheck={false} autoComplete="off" autoCapitalize="none" />
      </div>
    ) : (
      <div className={`space-y-4 p-4 ${card}`}>
        <dl aria-live="polite">
          <dt className={label}>{t("federation.remoteAddress")}</dt>
          <dd className="mt-1 break-all text-sm font-semibold text-ink">{preview.address}</dd>
          <dd className="mt-1 text-xs text-muted">
            {t("federation.expires", { at: new Date(preview.expiresAt).toLocaleString(language) })}
          </dd>
        </dl>
        <LocalServerAddress value={address} onChange={setAddress} disabled={pending} />
        {available.isPending && <div role="status" className="text-sm text-muted">{t("apiTokens.loading")}</div>}
        {available.error && <div role="alert" className="text-sm text-alarm"><RequestProblem error={available.error} /></div>}
        {available.data && <FederationRoleFields disabled={pending} offered={offered} roles={selected} onChange={setRoles} />}
      </div>
    )}
    <FormFooter error={error}>
      {preview === null ? <Link to={back} className={secondary}>{t("apiTokens.cancel")}</Link> :
        <button type="button" className={secondary} disabled={pending} onClick={() => {
          setPreview(null)
          setRoles(null)
          setError(null)
        }}>{t("federation.back")}</button>}
      <button type="submit" className={primary}
        disabled={pending || invitation.trim() === "" || (preview !== null && (selected.length === 0 || !available.isSuccess))}>
        {t(preview === null ? pending ? "federation.inspecting" : "federation.inspect" :
          pending ? "federation.linking" : "federation.link")}
      </button>
    </FormFooter>
  </form>
}
