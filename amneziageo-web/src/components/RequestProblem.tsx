import { ValidationMessage } from "@/components/FormValidation"
import axios from "axios"
import { complaint, complaintCode, reason } from "@/api/auth"
import { AdminDetails } from "@/components/AdminDetails"
import type { TextKey } from "@/i18n"
import { useText } from "@/i18n"

const help: Partial<Record<TextKey, TextKey>> = {
  "error.failed": "admin.request",
  "error.silent": "admin.request",
  "error.serverFailure": "admin.request",
  "error.forbidden": "admin.access",
  "error.hostRefused": "admin.request",
  "error.noRights": "admin.network",
  "error.noModule": "services.adminModule",
  "error.raiseFailed": "services.adminInterface",
  "error.webSocketDown": "services.adminProxy",
  "error.tunnelAccessUnconfirmed": "admin.firewall",
  "error.firewallRefused": "admin.firewall",
  "error.forwardingOff": "admin.firewall",
  "error.componentsUnavailable": "admin.component",
  "error.subscriptionFailed": "services.adminSubscription",
  "error.updatesFailed": "services.adminUpdates",
  "error.updatesDirectory": "services.adminUpdates",
  "error.proxyCertificateUnreadable": "admin.file",
  "error.proxyCertificateUntrusted": "services.adminCertificate",
  "certificate.outputFailed": "admin.file",
  "certificate.renewFailed": "services.adminRenew",
  "certificate.renewUnavailable": "services.adminCertificate",
  "inbound.notApplied": "admin.inbound",
}

type Failure = { error?: unknown; word?: TextKey; code?: string }

export function RequestDetails({ error, word, code }: Failure) {
  const t = useText()
  const key = word ?? (code ? reason(code) : complaint(error))
  const advice = help[key]
  if (!advice) {
    return null
  }

  const known = code && reason(code) !== "error.failed" ? code : complaintCode(error)
  const status = axios.isAxiosError(error) ? error.response?.status : null
  const diagnostic = [known, Number.isInteger(status) ? `HTTP ${status}` : ""].filter(Boolean).join(" · ")
  return <AdminDetails text={[t(key), diagnostic, t(advice)].filter(Boolean).join("\n")} />
}

export function RequestProblem({ error, word }: { error: unknown; word?: never } | { error?: never; word: TextKey }) {
  const t = useText()
  const key = word ?? complaint(error)
  return <><ValidationMessage>{t(key)}</ValidationMessage><RequestDetails error={error} word={key} /></>
}
