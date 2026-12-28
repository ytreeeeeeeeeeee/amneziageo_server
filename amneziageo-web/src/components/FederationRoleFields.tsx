import { useId } from "react"
import type { FederationDirection, RoleDirection } from "@/api/federation"
import { federationDirections, federationRoles } from "@/components/federationWords"
import { field, label } from "@/components/styles"
import { useText } from "@/i18n"

const directions: FederationDirection[] = ["send", "receive", "both"]

export function FederationRoleFields({ offered, roles, onChange, disabled }: {
  offered: RoleDirection[]
  roles: RoleDirection[]
  onChange: (roles: RoleDirection[]) => void
  disabled: boolean
}) {
  const t = useText()
  const group = useId()

  return <fieldset disabled={disabled}>
    <legend className="text-sm font-semibold text-ink">{t("federation.roles")}</legend>
    <div className="mt-2 divide-y divide-line">
      {offered.map((one) => {
        const picked = roles.find((item) => item.role === one.role)
        const options = one.direction === "both" ? directions : [one.direction]
        const name = t(federationRoles[one.role])

        return <div className="flex flex-col gap-2 py-2 sm:flex-row sm:items-center sm:justify-between" key={one.role}>
          <div className="min-w-0">
            <label htmlFor={`${group}-${one.role}`} className="flex items-center gap-2 text-sm text-ink">
              <input id={`${group}-${one.role}`} type="checkbox" className="size-4 shrink-0 accent-brand"
                checked={picked !== undefined} onChange={(event) => onChange(event.target.checked
                  ? [...roles, { role: one.role, direction: options[0] }]
                  : roles.filter((item) => item.role !== one.role))} />
              {name}
            </label>
          </div>
          {options.length === 1 ? <span className="text-sm text-muted">{t(federationDirections[options[0]])}</span> :
          <select aria-label={t("federation.directionFor", { role: name })}
            className={`min-w-0 sm:w-50 ${field}`} value={picked?.direction ?? options[0]}
            disabled={picked === undefined}
            onChange={(event) => onChange(roles.map((item) =>
              item.role === one.role ? { ...item, direction: event.target.value as FederationDirection } : item))}>
            {options.map((direction) => <option key={direction} value={direction}>{t(federationDirections[direction])}</option>)}
          </select>}
        </div>
      })}
    </div>
    {offered.length > 0 && roles.length === 0 && (
      <p className="mt-2 text-xs text-muted" role="status">{t("validation.services")}</p>
    )}
  </fieldset>
}

export function LocalServerAddress({ value, onChange, disabled }: {
  value: string
  onChange: (address: string) => void
  disabled: boolean
}) {
  const t = useText()
  const id = useId()
  return <div>
    <label htmlFor={id} className={label}>{t("federation.localAddress")}</label>
    <input id={id} type="url" required disabled={disabled} value={value}
      onChange={(event) => onChange(event.target.value)} placeholder="https://vpn.example.net:8443/panel/"
      className={`mt-1 ${field}`} spellCheck={false} autoComplete="url" />
  </div>
}
