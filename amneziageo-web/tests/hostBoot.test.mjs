import test from "node:test"
import assert from "node:assert/strict"
import { bootAlert, bootIssue, bootNotice, bootStep, repairAvailable, samePlan } from "../src/components/hostBootView.ts"
import { en } from "../src/i18n/en.ts"
import { ru } from "../src/i18n/ru.ts"

const report = {
  state: "bootRisk", current: "7.0.0-43-generic", next: "7.0.0-44-generic", target: "7.0.0-44-generic",
  reasons: ["missingInitrd"], canRepair: true, plan: ["rebuildInitrd", "updateGrub", "recheck"],
}
test("startup risks, module issues and the preserved working kernel have separate warnings", () => {
  for (const language of [en, ru]) {
    const t = (key) => language[key]
    const boot = bootNotice(report)
    assert.match(t(boot.heading), /файлов|Files/)
    assert.equal(bootNotice({ ...report, reasons: ["corruptInitrd"] }).heading, "hostBoot.bootRisk")
    assert.match(t(boot.impact), /SSH/)
    assert.match(t(boot.impact), /Не перезагружайте|Do not reboot/)
    assert.equal(boot.advice, undefined)
    assert.match(bootIssue(t, "missingInitrd"), /initrd/)
    const vpn = bootNotice({ ...report, state: "vpnRisk", reasons: ["missingModule"] })
    assert.match(t(vpn.heading), /AmneziaWG/)
    assert.doesNotMatch(t(vpn.impact), /SSH/)
    assert.match(t(vpn.impact), /VPN/)
    assert.match(t(vpn.advice), /может быть несовместима|may be incompatible/)
    assert.match(t(vpn.advice), /Перед обновлением ОС обновите AmneziaGeo|Update AmneziaGeo .* before upgrading the OS/)
    const fallback = bootNotice({ ...report, next: report.current, reasons: ["missingInitrd", "fallback"] })
    assert.equal(fallback.heading, "hostBoot.fallback")
    assert.doesNotMatch(t(fallback.impact), /SSH/)
    assert.equal(fallback.advice, undefined)
    assert.ok(t("hostBoot.technical"))
    assert.match(bootIssue(t, "container"), /container|контейнер/)
    assert.equal(bootIssue(t, "newReason"), t("hostBoot.issue.unknown"))
    assert.equal(bootStep(t, "newStep"), t("hostBoot.repairing"))
  }
})

test("a failed module and a boot problem retain both the impact and the upgrade order", () => {
  for (const module of ["missingModule", "dkmsFailed"]) {
    const reasons = ["missingInitrd", module, "dpkgPending"]
    const problem = bootNotice({ ...report, reasons })
    assert.equal(problem.impact, "hostBoot.bootImpact")
    assert.equal(problem.advice, "hostBoot.compatibility")
    const fallback = bootNotice({ ...report, reasons: [...reasons, "fallback"], next: report.current })
    assert.equal(fallback.impact, "hostBoot.fallbackImpact")
    assert.equal(fallback.advice, "hostBoot.compatibility")
  }
})

test("transient, unverified and healthy states do not report an incompatibility", () => {
  for (const state of ["updating", "repairing", "ready", "unknown", "unavailable"]) {
    assert.deepEqual(bootNotice({ ...report, state, reasons: ["dkmsFailed"] }), { heading: `hostBoot.${state}` })
  }
})

test("the dashboard only reports confirmed startup and VPN risks", () => {
  const t = (key) => ru[key]
  assert.equal(bootAlert(t, undefined, true), null)
  for (const [state, reason] of [
    ["ready", ""], ["unknown", "noGrub"], ["unavailable", "missingTool"], ["unavailable", "container"],
    ["unavailable", "timeout"], ["updating", "aptBusy"], ["repairing", "missingInitrd"],
  ]) {
    assert.equal(bootAlert(t, { ...report, state, reasons: [reason] }, true), null)
  }
})

test("dashboard links to the repair plan and reports only the relevant impact", () => {
  for (const language of [en, ru]) {
    const t = (key, values) => language[key].replace(/\{(\w+)\}/g, (_, name) => values[name])
    const boot = bootAlert(t, report, true)
    assert.match(boot.heading, /Операционная система|operating system/)
    assert.equal(boot.review, true)
    assert.ok(boot.details[0].includes(report.target))
    assert.match(boot.details[0], /initrd/)
    assert.match(boot.impact, /SSH/)
    assert.match(boot.guidance, /план восстановления|repair plan/)
    assert.match(boot.guidance, /повторите проверку|check again/)

    const vpn = bootAlert(t, { ...report, state: "vpnRisk", reasons: ["missingModule", "dkmsFailed"], plan: ["buildModule"] }, true)
    assert.match(vpn.heading, /VPN/)
    assert.equal(vpn.impact, null)
    assert.equal(vpn.details.length, 1)
    assert.match(vpn.details[0], /AmneziaWG/)
    assert.ok(vpn.details[0].includes(report.target))
    assert.equal(vpn.review, true)

    const fallback = bootAlert(t, { ...report, next: report.current, reasons: ["missingInitrd", "fallback"] }, true)
    assert.ok(fallback.heading.includes(report.target))
    assert.ok(fallback.heading.includes(report.current))
    assert.ok(fallback.details[0].includes(report.target))
    assert.ok(!fallback.details[0].includes(report.current))
    assert.equal(fallback.impact, null)
  }
})

test("manual guidance matches the issue, kernel and permissions", () => {
  for (const language of [en, ru]) {
    const t = (key, values) => language[key].replace(/\{(\w+)\}/g, (_, name) => values[name])
    const manual = { ...report, canRepair: false, plan: [], target: report.current, next: report.current }
    const boot = bootAlert(t, manual, true)
    assert.equal(boot.review, false)
    assert.doesNotMatch(boot.details[0], /нового|new/)
    assert.ok(boot.guidance.includes(report.current))
    assert.match(boot.guidance, /initrd/)
    assert.match(boot.guidance, /Проверить ещё раз|Check again/)
    assert.doesNotMatch(boot.guidance, /план восстановления|repair plan/)

    const vpn = bootAlert(t, { ...manual, state: "vpnRisk", reasons: ["missingModule", "missingHeaders", "unsupported"] }, true)
    assert.equal(vpn.review, false)
    assert.match(vpn.guidance, /заголовки|headers/)
    assert.match(vpn.guidance, /AmneziaWG/)
    assert.equal(vpn.impact, null)

    const restricted = bootAlert(t, report, false)
    assert.equal(restricted.review, false)
    assert.match(restricted.guidance, /администратора|administrator/)
    assert.equal(bootAlert(t, { ...report, plan: ["newAction"] }, true).review, false)
  }
})

test("only a known repair plan with an actionable target can be reviewed", () => {
  assert.equal(repairAvailable(report), true)
  for (const invalid of [{ target: "" }, { canRepair: false }, { state: "updating" }, { state: "repairing" },
    { state: "unknown" }, { state: "ready" }, { state: "unavailable" }, { plan: [] }, { plan: ["unknown"] }]) {
    assert.equal(repairAvailable({ ...report, ...invalid }), false)
  }
})

test("confirmation is bound to the reviewed kernel and ordered steps", () => {
  const reviewed = { target: report.target, plan: [...report.plan] }
  assert.equal(samePlan(reviewed, report), true)
  assert.equal(samePlan(reviewed, { ...report, target: report.current }), false)
  assert.equal(samePlan(reviewed, { ...report, plan: [...report.plan].reverse() }), false)
  assert.equal(samePlan(reviewed, { ...report, plan: report.plan.slice(1) }), false)
})
