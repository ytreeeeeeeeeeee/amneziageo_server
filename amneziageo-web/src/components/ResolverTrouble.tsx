import { ValidationMessage } from "@/components/FormValidation"
import { Link } from "react-router-dom"
import { scopes } from "@/api/scopes"
import { AdminDetails } from "@/components/AdminDetails"
import { CopyCommand } from "@/components/CopyCommand"
import type { Trouble } from "@/components/trouble"
import { useText } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function ResolverTrouble({ trouble }: { trouble: Trouble | null }) {
  const t = useText()
  const mayEdit = useAppSelector((s) => holds(s.auth.user, scopes.manageRouting))

  if (trouble === null) {
    return null
  }

  const firewall = trouble.kind === "kept"
  const edit = mayEdit && !firewall
  const cause = t(firewall ? "dns.troubleKept" : trouble.kind === "off" ? "templates.troubleOff" : "templates.troublePort")
  const step = t(trouble.kind === "off" ? "dns.enableResolver" : "dns.standardPort")
  const details = firewall
    ? t("dns.checkFirewall", { names: trouble.names.filter((name) => /^[a-zA-Z0-9._-]{1,15}$/.test(name)).join(", ") || "VPN" })
    : trouble.kind === "port"
      ? t("dns.checkPort", { port: trouble.port })
      : step

  return (
    <div role="alert" className="mt-2 rounded-md border border-alarm-line bg-alarm-soft px-3 py-2 text-xs leading-relaxed wrap-anywhere text-alarm">
      <ValidationMessage>{[cause, edit ? step : t("dns.askAdmin")].join(" ")}</ValidationMessage>
      {edit && <Link className="ml-1 text-brand-ink hover:underline" to="/routing/dns">{t("routing.dnsTool")}</Link>}
      <AdminDetails text={[cause, details, t("dns.routeVerify")].join("\n")}>
        {trouble.kind === "off" && <CopyCommand command="sudo amneziageo-server dns on" />}
        {firewall && <CopyCommand command="sudo amneziageo-server dns open" />}
      </AdminDetails>
    </div>
  )
}
