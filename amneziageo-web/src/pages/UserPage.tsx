import { UserRemove } from "@/pages/UserRemove"
import { FieldError } from "@/components/FormValidation"
import { FormFooter } from "@/components/FormFooter"
import { useState } from "react"
import { Link, Navigate, useNavigate, useParams } from "react-router-dom"
import { useRoles } from "@/api/roles"
import { fresh, useAddUser, useChangeUser, useUsers } from "@/api/users"
import type { User } from "@/api/users"
import { useTail } from "@/components/crumbs"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import { Flag, Line, Part, Pick, Regenerate, Switch } from "@/components/fields"
import { field, label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import { useSpot } from "@/store/spots"

export function UserPage() {
  const { name } = useParams()

  return name === undefined ? <NewUser /> : <HeldUser name={name} />
}

function NewUser() {
  const t = useText()
  const navigate = useNavigate()
  const back = useSpot("/settings/users")
  const add = useAddUser()
  useUsers(true)
  const catalog = useRoles()
  const [name, setName] = useState("")
  const [displayName, setDisplayName] = useState("")
  const [role, setRole] = useState("")
  const [password, setPassword] = useState("")
  const [mustChange, setMustChange] = useState(true)
  const [host, setHost] = useState(false)
  const [publicKey, setPublicKey] = useState("")
  const edited =
    name.length > 0 ||
    displayName.length > 0 ||
    role.length > 0 ||
    password.length > 0 ||
    !mustChange ||
    host ||
    publicKey.length > 0

  const { leave, prompt } = useEditorExit(edited, add.isPending)
  useTail([{ label: t("users.newTitle") }])

  async function save() {
    const { data: made } = await add.mutateAsync({
      name: name.trim(),
      displayName: displayName.trim(),
      role,
      password,
      mustChangePassword: mustChange,
      host,
      publicKey: publicKey.trim(),
    })
    leave(() => navigate(`/settings/users/${encodeURIComponent(made.name)}/edit`, { replace: true }))
  }

  function cancel() {
    add.reset()
    setName("")
    setDisplayName("")
    setRole("")
    setPassword("")
    setMustChange(true)
    setHost(false)
    setPublicKey("")
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={() => navigate(back)} pending={add.isPending} />
      {prompt}
      <Part title={t("users.partMain")}>
        <Line id="new-name" fault={edited && !name.trim() ? t("error.interfaceNameEmpty") : ""} caption={t("users.name")} value={name} onChange={setName} />

        <Line id="new-display" caption={t("users.displayName")} value={displayName} onChange={setDisplayName} />

        <Pick id="new-role" caption={t("users.role")} value={role} onChange={setRole}>
          <option value="">{t("role.none")}</option>
          {(catalog.data?.roles ?? []).map((one) => (
            <option key={one.name} value={one.name}>
              {one.title.length > 0 ? one.title : one.name}
            </option>
          ))}
        </Pick>

        {role.length > 0 ? (
          <div className="flex items-end pb-2.5">
            <Link to={`/settings/users/roles/${role}/edit`} className="text-sm text-brand-ink hover:text-brand-lit">
              {t("action.goTo")}
            </Link>
          </div>
        ) : (
          <div />
        )}

        <div>
          <Secret id="new-password" value={password} onChange={setPassword} />
          {edited && !password && <FieldError>{t("validation.password")}</FieldError>}
        </div>

        <div className="flex flex-wrap items-center gap-6 sm:col-span-2">
          <Flag id="new-must-change" caption={t("users.mustChange")} value={mustChange} onChange={setMustChange} />
          <Flag id="new-host" caption={t("users.host")} value={host} onChange={setHost} />
        </div>

        {host && (
          <div className="sm:col-span-2">
            <label className={label} htmlFor="new-key">
              {t("users.key")}
            </label>
            <textarea
              id="new-key"
              rows={3}
              value={publicKey}
              onChange={(e) => setPublicKey(e.target.value)}
              className={`mt-1 font-mono text-xs ${field}`}
            />
          </div>
        )}
      </Part>

      <FormFooter error={add.error}>
        <button type="button" onClick={cancel} disabled={!edited || add.isPending} className={secondary}>
          {t("users.cancel")}
        </button>
        <button
          type="button"
          onClick={() => void save().catch(() => undefined)}
          disabled={add.isPending || name.trim().length === 0 || password.length === 0}
          className={primary}
        >
          {add.isPending ? t("users.busy") : t("users.save")}
        </button>
      </FormFooter>
    </div>
  )
}

function HeldUser({ name }: { name: string }) {
  const t = useText()
  const back = useSpot("/settings/users")
  const users = useUsers(true)
  const held = (users.data ?? []).find((one) => one.name === name)
  useTail([{ label: name }])

  if (held === undefined) {
    return users.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("users.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  return <UserEditor key={name} held={held} back={back} />
}

function UserEditor({ held, back }: { held: User; back: string }) {
  const t = useText()
  const navigate = useNavigate()
  const { name } = held
  const catalog = useRoles()
  const change = useChangeUser()
  const [role, setRole] = useState<string | null>(null)
  const [enabled, setEnabled] = useState<boolean | null>(null)
  const [publicKey, setPublicKey] = useState("")

  const picked = role ?? held.role
  const on = enabled ?? held.enabled
  const edited = picked !== held.role || on !== held.enabled || publicKey.trim().length > 0

  const { leave, prompt } = useEditorExit(edited, change.isPending)

  async function save() {
    const key = publicKey.trim()
    await change.mutateAsync({
      name,
      change: key.length > 0 ? { role: picked, enabled: on, publicKey: key } : { role: picked, enabled: on },
    })
    clear()
  }

  function clear() {
    setRole(null)
    setEnabled(null)
    setPublicKey("")
  }

  function cancel() {
    change.reset()
    clear()
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={() => navigate(back)} pending={change.isPending} />
      {prompt}
      <Part title={t("users.partMain")}>
        <div className="sm:col-span-2">
          <Switch id="edit-enabled" caption={t("users.on")} value={on} onChange={setEnabled} />
        </div>

        <Pick id="edit-role" caption={t("users.role")} value={picked} onChange={setRole}>
          <option value="">{t("role.none")}</option>
          {(catalog.data?.roles ?? []).map((one) => (
            <option key={one.name} value={one.name}>
              {one.title.length > 0 ? one.title : one.name}
            </option>
          ))}
        </Pick>

        {picked.length > 0 ? (
          <div className="flex items-end pb-2.5">
            <Link to={`/settings/users/roles/${picked}/edit`} className="text-sm text-brand-ink hover:text-brand-lit">
              {t("action.goTo")}
            </Link>
          </div>
        ) : (
          <div />
        )}

        <div className="sm:col-span-2">
          <button
            type="button"
            onClick={() => navigate(`/settings/users/${name}/password`)}
            className={secondary}
          >
            {t("users.changePassword")}
          </button>
        </div>

        {held.hostUser.length > 0 && (
          <div className="sm:col-span-2">
            <label className={label} htmlFor="edit-key">
              {t("users.key")}
            </label>
            <textarea
              id="edit-key"
              rows={3}
              value={publicKey}
              placeholder={held.hasKey ? t("users.keyHeld") : ""}
              onChange={(e) => setPublicKey(e.target.value)}
              className={`mt-1 font-mono text-xs ${field}`}
            />
          </div>
        )}
      </Part>

      <FormFooter error={change.error} leave={leave} busy={change.isPending}
        removal={(controls) => <UserRemove {...controls} held={held} back={back} />}>
        <button
          type="button"
          onClick={cancel}
          disabled={!edited || change.isPending}
          className={secondary}
        >
          {t("users.cancel")}
        </button>
        <button
          type="button"
          onClick={() => void save().catch(() => undefined)}
          disabled={!edited || change.isPending}
          className={primary}
        >
          {change.isPending ? t("users.busy") : t("users.save")}
        </button>
      </FormFooter>
    </div>
  )
}

function Secret({ id, value, onChange }: { id: string; value: string; onChange: (value: string) => void }) {
  const t = useText()

  return (
    <div>
      <label className={label} htmlFor={id}>
        {t("users.password")}
      </label>
      <div className="mt-1 flex gap-2">
        <input id={id} value={value} onChange={(e) => onChange(e.target.value)} className={field} />
        <Regenerate title={t("users.generate")} onClick={() => onChange(fresh())} />
      </div>
    </div>
  )
}
