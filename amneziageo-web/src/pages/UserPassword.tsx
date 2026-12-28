import { FieldError } from "@/components/FormValidation"
import { FormFooter } from "@/components/FormFooter"
import { useState } from "react"
import { useNavigate, useParams } from "react-router-dom"
import { fresh, useSetPassword } from "@/api/users"
import { useTail } from "@/components/crumbs"
import { EditorClose, useEditorExit } from "@/components/EditorExit"
import { Flag, Part, Regenerate } from "@/components/fields"
import { field, label, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"

export function UserPassword() {
  const t = useText()
  const navigate = useNavigate()
  const { name = "" } = useParams()
  const set = useSetPassword()
  const [password, setPassword] = useState("")
  const [mustChange, setMustChange] = useState(true)
  const [savedMustChange, setSavedMustChange] = useState(true)
  const edited = password.length > 0 || mustChange !== savedMustChange
  const { prompt } = useEditorExit(edited, set.isPending)

  useTail([{ label: name, to: `/settings/users/${name}/edit` }, { label: t("users.password") }])

  async function save() {
    await set.mutateAsync({ name, password, mustChangePassword: mustChange })
    setPassword("")
    setSavedMustChange(mustChange)
  }

  function cancel() {
    set.reset()
    setPassword("")
    setMustChange(savedMustChange)
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <EditorClose onClose={() => navigate(`/settings/users/${name}/edit`)} pending={set.isPending} />
      {prompt}
      <Part title={t("users.passwordTitle", { name })}>
        <div className="sm:col-span-2">
          <label className={label} htmlFor="set-password">
            {t("users.password")}
          </label>
          <div className="mt-1 flex gap-2">
            <input
              id="set-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              className={field}
            />
            <Regenerate title={t("users.generate")} onClick={() => setPassword(fresh())} />
          </div>
          {edited && !password && <FieldError>{t("validation.password")}</FieldError>}
        </div>

        <div className="sm:col-span-2">
          <Flag id="set-must-change" caption={t("users.mustChange")} value={mustChange} onChange={setMustChange} />
        </div>
      </Part>

      <FormFooter error={set.error}>
        <button type="button" onClick={cancel} disabled={!edited || set.isPending} className={secondary}>
          {t("users.cancel")}
        </button>
        <button
          type="button"
          onClick={() => void save().catch(() => undefined)}
          disabled={set.isPending || password.length === 0}
          className={primary}
        >
          {set.isPending ? t("users.busy") : t("users.save")}
        </button>
      </FormFooter>
    </div>
  )
}
