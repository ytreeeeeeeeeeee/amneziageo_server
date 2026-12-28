import type { Text, TextKey } from "@/i18n"

const checks: Record<string, TextKey> = {
  "the file of the log could not be opened": "access.storage",
  "another program holds the log group of the firewall": "access.inUse",
  "the kernel does not hand logged packets to programs": "access.unsupported",
  "the panel may not read the log of the firewall": "access.denied",
}

export function accessAdvice(t: Text, fault: string) {
  const key = Object.hasOwn(checks, fault) ? checks[fault] : "access.unknown"
  return t(key) + " " + t("access.verify")
}
