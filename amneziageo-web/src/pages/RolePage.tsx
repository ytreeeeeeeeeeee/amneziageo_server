import { RoleRemove } from "@/pages/RoleRemove"
import { FormFooter } from "@/components/FormFooter"
import { useState } from "react"
import { Navigate, useNavigate, useParams } from "react-router-dom"
import { useApiTokens } from "@/api/apiTokens"
import { useAddRole, useChangeRole, useRoles } from "@/api/roles"
import { useUsers } from "@/api/users"
import type { Role, RoleList } from "@/api/roles"
import { useTail } from "@/components/crumbs"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import { Line, LinkLine, Links, Part } from "@/components/fields"
import { tokenItems, userItems } from "@/components/members"
import { label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { same } from "@/store/draftSlice"
import { useSpot } from "@/store/spots"

export function RolePage() {
  const { name } = useParams()

  return name === undefined ? <NewRole /> : <HeldRole name={name} />
}

function NewRole() {
  const t = useText()
  const navigate = useNavigate()
  const back = useSpot("/settings/users")
  const catalog = useRoles()
  const add = useAddRole()
  const [name, setName] = useState("")
  const [title, setTitle] = useState("")
  const [held, setHeld] = useState<string[]>([])
  const users = useUsers(true).data ?? []
  const [members, setMembers] = useState<string[]>([])
  const edited = name.length > 0 || title.length > 0 || held.length > 0 || members.length > 0

  const { leave, prompt } = useEditorExit(edited, add.isPending)
  useTail([{ label: t("roles.newTitle") }])

  async function save() {
    const { data: made } = await add.mutateAsync({
      name: name.trim(),
      title: title.trim(),
      scopes: held,
      ...(members.length > 0 ? { users: members } : {}),
    })
    leave(() => navigate(`/settings/users/roles/${encodeURIComponent(made.name)}/edit`, { replace: true }))
  }

  function cancel() {
    add.reset()
    setName("")
    setTitle("")
    setHeld([])
    setMembers([])
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={() => navigate(back)} pending={add.isPending} />
      {prompt}
      <Part title={t("roles.partMain")}>
        <Line id="new-role-name" fault={edited && !name.trim() ? t("error.interfaceNameEmpty") : ""} caption={t("roles.name")} value={name} onChange={setName} />
        <Line id="new-role-title" caption={t("roles.label")} value={title} onChange={setTitle} />
        <Rights all={catalog.data?.scopes ?? []} held={held} onChange={setHeld} />
      </Part>

      <Part title={t("roles.users")}>
        <div className="sm:col-span-2">
          <Links
            id="new-role-users"
            value={members}
            items={userItems(users, catalog.data?.roles ?? [], t("role.none"))}
            placeholder={t("roles.addUser")}
            onChange={setMembers}
          />
        </div>
      </Part>

      <FormFooter error={add.error}>
        <button type="button" onClick={cancel} disabled={!edited || add.isPending} className={secondary}>
          {t("roles.cancel")}
        </button>
        <button
          type="button"
          onClick={() => void save().catch(() => undefined)}
          disabled={add.isPending || name.trim().length === 0}
          className={primary}
        >
          {add.isPending ? t("roles.busy") : t("roles.save")}
        </button>
      </FormFooter>
    </div>
  )
}

function HeldRole({ name }: { name: string }) {
  const t = useText()
  const back = useSpot("/settings/users")
  const catalog = useRoles()
  const held = catalog.data?.roles.find((one) => one.name === name)
  useTail([{ label: name }])

  if (catalog.data === undefined || held === undefined) {
    return catalog.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("roles.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  return <RoleEditor key={name} held={held} catalog={catalog.data} back={back} />
}

function RoleEditor({ held, catalog, back }: { held: Role; catalog: RoleList; back: string }) {
  const t = useText()
  const navigate = useNavigate()
  const { name, builtin } = held
  const change = useChangeRole()
  const [title, setTitle] = useState<string | null>(null)
  const [scopes, setScopes] = useState<string[] | null>(null)
  const users = useUsers(true).data ?? []
  const tokens = useApiTokens().data ?? []
  const [members, setMembers] = useState<string[] | null>(null)

  const shown = title ?? held.title
  const rights = scopes ?? held.scopes
  const holding = users.filter((one) => one.role === name).map((one) => one.name)
  const team = members ?? holding
  const mine = tokens.filter((one) => one.role === name)
  const edited = shown.trim() !== held.title ||
    (!builtin && !same(rights, held.scopes)) ||
    (members !== null && !same(members, holding))

  const { leave, prompt } = useEditorExit(edited, change.isPending)

  async function save() {
    await change.mutateAsync({
      name,
      change: {
        ...(builtin ? { title: shown.trim() } : { title: shown.trim(), scopes: rights }),
        ...(members === null ? {} : { users: members }),
      },
    })
    clear()
  }

  function clear() {
    setTitle(null)
    setScopes(null)
    setMembers(null)
  }

  function cancel() {
    change.reset()
    clear()
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={() => navigate(back)} pending={change.isPending} />
      {prompt}
      <Part title={t("roles.partMain")}>
        <Line id="edit-role-title" caption={t("roles.label")} value={shown} onChange={setTitle} />
        <div />
        <Rights all={catalog.scopes} held={rights} onChange={setScopes} locked={builtin} />
      </Part>

      <Part title={t("roles.users")}>
        <div className="sm:col-span-2">
          <Links
            id="role-users"
            value={team}
            items={userItems(users, catalog.roles, t("role.none"))}
            placeholder={t("roles.addUser")}
            fixed={holding}
            onChange={setMembers}
          />
        </div>
      </Part>

      <Part title={t("roles.tokens")}>
        <div className="text-sm text-ink sm:col-span-2">
          {mine.length === 0 ? t("clients.dash") : <LinkLine items={tokenItems(mine)} />}
        </div>
      </Part>

      <FormFooter error={change.error} leave={leave} busy={change.isPending}
        removal={builtin ? undefined : (controls) => <RoleRemove {...controls} held={held} back={back} />}>
        <button
          type="button"
          onClick={cancel}
          disabled={!edited || change.isPending}
          className={secondary}
        >
          {t("roles.cancel")}
        </button>
        <button
          type="button"
          onClick={() => void save().catch(() => undefined)}
          disabled={!edited || change.isPending}
          className={primary}
        >
          {change.isPending ? t("roles.busy") : t("roles.save")}
        </button>
      </FormFooter>
    </div>
  )
}

function Rights({
  all,
  held,
  onChange,
  locked = false,
}: {
  all: string[]
  held: string[]
  onChange: (scopes: string[]) => void
  locked?: boolean
}) {
  const t = useText()

  function toggle(scope: string, on: boolean) {
    onChange(on ? [...held, scope] : held.filter((one) => one !== scope))
  }

  return (
    <div className="sm:col-span-2">
      <span className={label}>{t("roles.rights")}</span>
      <div className="mt-1 flex flex-col gap-2">
        {all.map((scope) => (
          <label key={scope} className="flex items-center gap-2 text-sm text-muted" htmlFor={`scope-${scope}`}>
            <input
              id={`scope-${scope}`}
              type="checkbox"
              checked={held.includes(scope)}
              disabled={locked}
              onChange={(e) => toggle(scope, e.target.checked)}
              className="size-4 accent-brand"
            />
            {t(`scope.${scope}` as TextKey)}
          </label>
        ))}
      </div>
    </div>
  )
}
