import type { BootPlan, HostBoot } from "@/api/hostBoot"
import type { Text, TextKey } from "@/i18n"

const steps: Record<string, TextKey> = {
  updateModule: "hostBoot.step.updateModule",
  configurePackages: "hostBoot.step.configurePackages",
  buildModule: "hostBoot.step.buildModule",
  rebuildInitrd: "hostBoot.step.rebuildInitrd",
  updateGrub: "hostBoot.step.updateGrub",
  recheck: "hostBoot.step.recheck",
}

const issues: Record<string, TextKey> = {
  noGrub: "hostBoot.issue.noGrub",
  unknownTarget: "hostBoot.issue.unknownTarget",
  missingKernel: "hostBoot.issue.missingKernel",
  missingInitrd: "hostBoot.issue.missingInitrd",
  unboundInitrd: "hostBoot.issue.unboundInitrd",
  corruptInitrd: "hostBoot.issue.corruptInitrd",
  missingDrivers: "hostBoot.issue.missingDrivers",
  uncheckedDrivers: "hostBoot.issue.uncheckedDrivers",
  dpkgPending: "hostBoot.issue.dpkgPending",
  missingModule: "hostBoot.issue.missingModule",
  dkmsFailed: "hostBoot.issue.dkmsFailed",
  diskFull: "hostBoot.issue.diskFull",
  noAccess: "hostBoot.issue.noAccess",
  unavailable: "hostBoot.issue.unavailable",
  aptBusy: "hostBoot.issue.aptBusy",
  invalidImage: "hostBoot.issue.invalidImage",
  container: "hostBoot.issue.container",
  missingTool: "hostBoot.issue.missingTool",
  checkFailed: "hostBoot.issue.checkFailed",
  timeout: "hostBoot.issue.timeout",
  repository: "hostBoot.issue.repository",
  noCandidate: "hostBoot.issue.noCandidate",
  configurePackages: "hostBoot.issue.configurePackages",
  buildModule: "hostBoot.issue.buildModule",
  rebuildInitrd: "hostBoot.issue.rebuildInitrd",
  updateGrub: "hostBoot.issue.updateGrub",
  repairFailed: "hostBoot.issue.repairFailed",
  planChanged: "hostBoot.issue.planChanged",
  busy: "hostBoot.issue.busy",
  missingHeaders: "hostBoot.issue.missingHeaders",
  unsupported: "hostBoot.issue.unsupported",
  held: "hostBoot.issue.held",
  failed: "hostBoot.issue.repairFailed",
}

interface BootNotice {
  heading: TextKey
  impact?: TextKey
  advice?: TextKey
}

export function bootNotice(report: HostBoot): BootNotice {
  if (report.state !== "bootRisk" && report.state !== "vpnRisk") {
    return { heading: `hostBoot.${report.state}` }
  }

  const moduleRisk = report.state === "vpnRisk" || report.reasons.some((code) => code === "missingModule" || code === "dkmsFailed")
  const advice = moduleRisk ? "hostBoot.compatibility" : undefined
  if (report.reasons.includes("fallback")) {
    return { heading: "hostBoot.fallback", impact: "hostBoot.fallbackImpact", advice }
  }
  if (report.state === "vpnRisk") {
    return { heading: "hostBoot.vpnRisk", impact: "hostBoot.vpnImpact", advice }
  }
  const missingFiles = report.reasons.includes("missingInitrd") || report.reasons.includes("missingKernel")
  return {
    heading: missingFiles ? "hostBoot.missingFiles" : "hostBoot.bootRisk",
    impact: "hostBoot.bootImpact",
    advice,
  }
}

const manualSteps = {
  diskFull: "space",
  missingKernel: "kernel",
  invalidImage: "kernel",
  missingHeaders: "headers",
  dpkgPending: "packages",
  missingModule: "module",
  dkmsFailed: "module",
  missingDrivers: "drivers",
  missingInitrd: "initrd",
  corruptInitrd: "initrd",
  unboundInitrd: "grub",
} as const

type BootProblem = keyof typeof manualSteps

export function bootAlert(t: Text, report: HostBoot | undefined, administrator: boolean) {
  if (!report || (report.state !== "bootRisk" && report.state !== "vpnRisk")) {
    return null
  }

  const { state, target, next, reasons } = report
  const kind = reasons.includes("fallback") ? "fallback" : state
  const kernel = target || next || t("hostBoot.undetermined")
  const problems = (Object.keys(manualSteps) as BootProblem[]).filter((code) =>
    reasons.includes(code) && !(code === "dkmsFailed" && reasons.includes("missingModule")))
  const details = problems.map((code) => {
    if (code === "missingInitrd" && report.current && target && target !== report.current && kind !== "fallback") {
      return t("hostBoot.alert.newInitrd", { kernel })
    }
    return t(`hostBoot.alert.${code}`, { kernel })
  })

  const review = administrator && repairAvailable(report)
  const actions = new Set(problems.map((code) => manualSteps[code]))
  const instructions = Array.from(actions, (step) => t(`hostBoot.manual.${step}`, { kernel }))
  if (instructions.length === 0) {
    instructions.push(t("hostBoot.manual.inspect", { kernel }))
  }

  return {
    heading: t(`hostBoot.alert.${kind}`, { kernel, next }),
    details,
    impact: kind === "bootRisk" ? t("hostBoot.alert.ssh") : null,
    review,
    guidance: !administrator ? t("hostBoot.alert.admin") :
      review ? t("hostBoot.alert.plan") :
      [...instructions, t("hostBoot.alert.recheck")].join(" "),
  }
}

export function bootIssue(t: Text, code: string): string {
  return Object.hasOwn(issues, code) ? t(issues[code]) : t("hostBoot.issue.unknown")
}

export function bootAdvice(t: Text, report: HostBoot, mayRepair: boolean) {
  const { state, current, next, target, reasons, error } = report
  const uncertain = state === "unknown" || state === "unavailable"
  if (!uncertain && state !== "bootRisk" && state !== "vpnRisk" && !error) {
    return null
  }

  const message = uncertain
    ? reasons.includes("container") ? "hostBoot.outside" : reasons.includes("missingTool") ? "hostBoot.noTool" : "hostBoot.uncertain"
    : mayRepair && repairAvailable(report) ? "hostBoot.plan" : "hostBoot.help"
  const kernels = [
    [t("hostBoot.current"), current], [t("hostBoot.next"), next], [t("hostBoot.target"), target !== next ? target : ""],
  ].filter(([, value]) => /^\d+\.\d+\.\d+[\w.+~-]{0,80}$/.test(value))
  const issues = [...new Set([...reasons, error].filter((code) => code && code !== "fallback").map((code) => bootIssue(t, code)))]
  const text = [
    t(bootNotice(report).heading),
    ...kernels.map(([label, version]) => label + " " + version),
    ...issues,
    reasons.includes("container") ? t("hostBoot.hostOnly") + " sudo amneziageo-server boot-check" : t("hostBoot.alert.recheck"),
  ]
  return { message: t(message), text: text.join("\n") }
}

export function bootStep(t: Text, code: string): string {
  return Object.hasOwn(steps, code) ? t(steps[code]) : t("hostBoot.repairing")
}

export function repairAvailable(report: HostBoot): boolean {
  return report.canRepair && (report.state === "bootRisk" || report.state === "vpnRisk") &&
    !!report.target && report.plan.length > 0 && report.plan.every((code) => Object.hasOwn(steps, code))
}

export function samePlan(reviewed: BootPlan, latest: BootPlan): boolean {
  return reviewed.target === latest.target && reviewed.plan.length === latest.plan.length &&
    reviewed.plan.every((step, index) => step === latest.plan[index])
}
