import type { Text, TextKey } from "@/i18n"

const said: Record<string, TextKey> = {
  "certificate-missing": "services.certificateMissing",
  "certificate-unreadable": "services.certificateFile",
  "certificate-expired": "services.certificateRanOut",
  "certificate-name": "services.certificateName",
  "certificate-self-signed": "services.certificateSelfSigned",
  "certificate-no-intermediate": "services.certificateNoIntermediate",
  "certificate-untrusted": "services.certificateUntrusted",
  "certificate-old-android": "services.certificateOldAndroid",
}

export function certificateWhy(code: string, detail: string, t: Text, language: string): string | null {
  if (!Object.hasOwn(said, code)) {
    return null
  }
  if (code === "certificate-expired" && /^\d{4}-\d{2}-\d{2}$/.test(detail) && Number.isFinite(Date.parse(detail))) {
    return t("services.certificateExpired", { date: new Date(detail).toLocaleDateString(language, { timeZone: "UTC" }) })
  }

  return t(said[code])
}
