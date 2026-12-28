import { FormFooter } from "@/components/FormFooter"
import { RequestProblem } from "@/components/RequestProblem"
import { useRef, useState } from "react"
import type { FormEvent } from "react"
import { Link } from "react-router-dom"
import { createInvitation, useFederationRoles } from "@/api/federation"
import type { RoleDirection } from "@/api/federation"
import { useTail } from "@/components/crumbs"
import { FederationRoleFields, LocalServerAddress } from "@/components/FederationRoleFields"
import { card, field, label, primary, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import { useServerEntry } from "@/components/useServerEntry"

export function FederationInvite() {
  const t = useText()
  const language = useLanguage()
  const { back, role } = useServerEntry()
  const available = useFederationRoles()
  const [address, setAddress] = useState(document.baseURI)
  const [choice, setRoles] = useState<RoleDirection[] | null>(null)
  const offered: RoleDirection[] = (available.data ?? []).map((item) => ({ role: item, direction: "both" }))
  const roles = (choice ?? offered.filter((item) => item.role === role))
    .filter((item) => available.data?.includes(item.role))
  const [created, setCreated] = useState<Awaited<ReturnType<typeof createInvitation>> | null>(null)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const [copied, setCopied] = useState(false)
  const text = useRef<HTMLTextAreaElement>(null)
  useTail([{ label: t("federation.createInvitation") }])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || roles.length === 0) { return }
    setPending(true)
    setError(null)
    try {
      setCreated(await createInvitation(address.trim(), roles))
    } catch (failure) {
      setError(failure)
    } finally {
      setPending(false)
    }
  }

  async function copy() {
    if (created === null) { return }
    try {
      await navigator.clipboard.writeText(created.invitation)
      setCopied(true)
    } catch {
      text.current?.focus()
      text.current?.select()
    }
  }

  if (created !== null) {
    return <div className="mt-4 flex min-w-0 flex-col gap-4">
      <div className={`space-y-3 p-4 ${card}`}>
        <label htmlFor="federation-created" className={label}>{t("federation.invitation")}</label>
        <textarea id="federation-created" ref={text} value={created.invitation} readOnly rows={4} spellCheck={false}
          className={`font-mono ${field}`} />
        <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted">
          <span>{t("federation.invitationOnce")}</span>
          <span>{t("federation.expires", { at: new Date(created.expiresAt).toLocaleString(language) })}</span>
        </div>
      </div>
      <FormFooter>
        <button type="button" className={secondary} onClick={() => void copy()} aria-live="polite">
          {t(copied ? "apiTokens.copied" : "apiTokens.copy")}
        </button>
        <Link to={back} className={primary}>{t("apiTokens.done")}</Link>
      </FormFooter>
    </div>
  }

  return <form className="mt-4 flex min-w-0 flex-col gap-4" onSubmit={(event) => void submit(event)} aria-busy={pending}>
    <div className={`space-y-4 p-4 ${card}`}>
      <LocalServerAddress value={address} onChange={setAddress} disabled={pending} />
      {available.isPending && <div role="status" className="text-sm text-muted">{t("apiTokens.loading")}</div>}
      {available.error && <div role="alert" className="text-sm text-alarm"><RequestProblem error={available.error} /></div>}
      {available.data && <FederationRoleFields disabled={pending}
        offered={offered}
        roles={roles} onChange={setRoles} />}
    </div>
    <FormFooter error={error}>
      <Link to={back} className={secondary}>{t("apiTokens.cancel")}</Link>
      <button type="submit" className={primary} disabled={pending || roles.length === 0 || !available.isSuccess}>
        {t(pending ? "federation.creating" : "federation.createInvitation")}
      </button>
    </FormFooter>
  </form>
}
