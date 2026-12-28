import type { FileFault } from "@/api/clientUpdates"
import type { Text, TextKey } from "@/i18n"

const blockers: Record<string, TextKey> = {
  manual: "update.blocker.manual",
  "no-root": "update.blocker.no-root",
  "no-systemd": "update.blocker.no-systemd",
  "no-docker": "update.blocker.no-docker",
  "no-container": "update.blocker.no-container",
  "no-compose": "update.blocker.no-compose",
  "compose-elsewhere": "update.blocker.compose-elsewhere",
  "no-data": "update.blocker.no-data",
}

export function updateBlocker(t: Text, blocker: string) {
  const key = Object.hasOwn(blockers, blocker) ? blockers[blocker] : "update.blocker.other"
  return t(key) + " " + t("update.blocker.verify")
}

export function updateCheck(t: Text, error: string, mayCheck: boolean) {
  if (error === "update-no-key") {
    return { message: t("update.noKey"), advice: t("update.verifyKey") }
  }

  return { message: t(mayCheck ? "update.fault" : "update.readOnly"), advice: t("update.checkSource") }
}

const releaseIssues: Record<string, { key: TextKey; expected?: string[] }> = {
  control: { key: "releases.noControl" },
  libraries: { key: "releases.noLibraries" },
  unreadable: { key: "releases.unreadable" },
  format: { key: "releases.notFormat", expected: ["exe", "deb", "apk", "patch"] },
  arch: {
    key: "releases.builtFor",
    expected: ["x64", "arm64", "amd64", "arm64-v8a", "armeabi-v7a", "x86_64", "arm64-v8a, armeabi-v7a, x86_64"],
  },
  package: { key: "releases.packageIs", expected: ["amneziageo", "amneziageo-gui"] },
}

export function releaseFileProblem(t: Text, { reason, wanted }: FileFault) {
  const issue = Object.hasOwn(releaseIssues, reason) ? releaseIssues[reason] : null
  if (!issue || (issue.expected && !issue.expected.includes(wanted))) {
    return t("error.badReleaseFile")
  }
  return issue.expected ? t(issue.key, { wanted }) : t(issue.key)
}
