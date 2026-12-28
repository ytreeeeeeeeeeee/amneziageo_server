import { RequestProblem } from "@/components/RequestProblem"
import type { ReactNode } from "react"
import { useComponents, useEmbedded } from "@/api/components"
import type { ComponentRole, ComponentState, InstalledComponent } from "@/api/components"
import { ComponentPower, EmbeddedPower } from "@/components/ComponentPower"
import { scopes } from "@/api/scopes"
import { ComponentStatus } from "@/components/ComponentStatus"
import { LinkedServers } from "./Servers"
import { card } from "@/components/styles"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function ComponentPage({ role, children }: { role: ComponentRole; children: ReactNode }) {
  const user = useAppSelector((s) => s.auth.user)
  const read = holds(user, scopes.readState)
  const catalog = useComponents(read)
  const component = catalog.data?.[role]
  const embedded = useEmbedded()
  const canEdit = role === "proxy" ? read : holds(user, scopes.manageAccess)
    && (role !== "updates" || holds(user, scopes.manageClientUpdates))

  return <>
    {read && component && <div className="mt-4 flex min-w-0 flex-col gap-4">
      <ComponentControls key={role} role={role} component={component} queryError={catalog.error} />
      <LinkedServers role={role} />
    </div>}
    {!read && canEdit && role !== "proxy" && embedded(role) && <div className={`mt-4 p-4 ${card}`}>
      <EmbeddedPower role={role} />
    </div>}
    {embedded(role) && canEdit && children}
  </>
}

function ComponentControls({
  role,
  component,
  queryError,
}: {
  role: ComponentRole
  component: InstalledComponent
  queryError: Error | null
}) {
  const t = useText()
  const state: ComponentState = queryError === null ? component.state : "unknown"
  return (
    <>
      <section className={`flex flex-wrap items-center justify-between gap-4 p-4 ${card}`}>
        <div className="min-w-0 flex-1 basis-44">
          <h2 className="text-sm font-semibold text-ink">{t("servers.local")}</h2>
          <p className="mt-1 break-all text-sm text-muted">{window.location.host}</p>
        </div>
        <dl className="grid min-w-0 grid-cols-[auto_1fr] items-baseline gap-x-4 gap-y-1 text-sm">
          <dt className="text-muted">{t("components.state")}</dt>
          <dd className="font-medium" aria-live="polite"><ComponentStatus role={role} component={component} state={state} /></dd>
          {(component.kind === "docker" || component.kind === "package") && (
            <>
              <dt className="text-muted">{t("components.kind")}</dt>
              <dd>{t(`components.${component.kind}`)}</dd>
            </>
          )}
        </dl>
        <ComponentPower role={role} component={component} disabled={queryError !== null} />
      </section>
      {queryError !== null && <div className="text-sm text-alarm" role="alert"><RequestProblem error={queryError} /></div>}
    </>
  )
}
