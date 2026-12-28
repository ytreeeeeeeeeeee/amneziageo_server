import { Navigate, Outlet, useOutletContext } from "react-router-dom"
import { useText } from "@/i18n"
import { useAppSelector } from "@/store/hooks"
import { holds } from "@/store/authSlice"
import { TermsGate } from "@/components/TermsGate"

export function RequireAuth() {
  const status = useAppSelector((s) => s.auth.status)

  if (status === "must-change") {
    return <Navigate to="/password" state={{ temporaryLogin: true }} replace />
  }

  return status === "active" ? (
    <TermsGate>
      <Outlet />
    </TermsGate>
  ) : (
    <Navigate to="/login" replace />
  )
}

export function RequireScope({ scope, or }: { scope: string; or?: string }) {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const context = useOutletContext()

  return holds(user, scope) || (or !== undefined && holds(user, or)) ? (
    <Outlet context={context} />
  ) : (
    <div className="rounded border border-line bg-surface p-6 text-sm text-muted">{t("access.denied")}</div>
  )
}
