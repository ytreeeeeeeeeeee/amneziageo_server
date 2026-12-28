import test from "node:test"
import assert from "node:assert/strict"
import { accessAdvice } from "../src/components/accessAdvice.ts"
import { bootAdvice } from "../src/components/hostBootView.ts"
import { releaseFileProblem, updateBlocker, updateCheck } from "../src/components/updateAdvice.ts"
import { syncAdvice } from "../src/components/releaseSyncState.ts"
import { en } from "../src/i18n/en.ts"
import { ru } from "../src/i18n/ru.ts"

const secret = "https://example.test/?token=do-not-copy"
const translations = [en, ru].map((dictionary) => (key, values) =>
  dictionary[key].replace(/\{(\w+)\}/g, (_, name) => values[name]))

test("a startup check that could not run does not claim that a reboot will fail", () => {
  const report = {
    state: "unavailable", current: "7.0.0-43-generic", next: secret, target: "", error: "", reasons: ["missingTool", secret],
  }
  for (const t of translations) {
    const advice = bootAdvice(t, report, false)
    assert.equal(advice.message, t("hostBoot.noTool"))
    assert.ok(advice.text.includes(report.current))
    assert.ok(advice.text.includes(t("hostBoot.issue.missingTool")))
    assert.ok(!advice.text.includes(secret))
    assert.ok(!advice.text.includes(t("hostBoot.bootImpact")))
    assert.equal(bootAdvice(t, { ...report, state: "ready", reasons: [] }, true), null)
    const container = bootAdvice(t, { ...report, reasons: ["container"] }, true)
    assert.equal(container.message, t("hostBoot.outside"))
    assert.match(container.text, /amneziageo-server boot-check/)
  }
})

test("only administrators with a usable startup repair plan are directed to open it", () => {
  const report = {
    state: "bootRisk", target: "7.0.0-44-generic", current: "", next: "", error: "",
    plan: ["rebuildInitrd", "recheck"], canRepair: true, reasons: ["missingInitrd"],
  }
  for (const t of translations) {
    assert.equal(bootAdvice(t, report, true).message, t("hostBoot.plan"))
    assert.equal(bootAdvice(t, report, false).message, t("hostBoot.help"))
    assert.equal(bootAdvice(t, { ...report, plan: ["newAction"] }, true).message, t("hostBoot.help"))
    assert.ok(bootAdvice(t, report, false).text.includes(t("hostBoot.alert.recheck")))
  }
})

test("connection log support text distinguishes known causes without echoing exceptions", () => {
  for (const t of translations) {
    for (const [problem, key] of [
      ["the file of the log could not be opened", "access.storage"],
      ["another program holds the log group of the firewall", "access.inUse"],
      ["the kernel does not hand logged packets to programs", "access.unsupported"],
      ["the panel may not read the log of the firewall", "access.denied"],
      [secret, "access.unknown"],
      ["constructor", "access.unknown"],
    ]) {
      assert.equal(accessAdvice(t, problem), t(key) + " " + t("access.verify"))
    }
  }
})

test("update instructions reflect check permissions, known blockers and key problems", () => {
  for (const t of translations) {
    assert.equal(updateCheck(t, secret, false).message, t("update.readOnly"))
    assert.equal(updateCheck(t, "update-check-failed", true).message, t("update.fault"))
    assert.equal(updateCheck(t, "update-no-key", true).advice, t("update.verifyKey"))
    assert.ok(updateBlocker(t, "no-docker").includes(t("update.blocker.no-docker")))
    assert.ok(updateBlocker(t, secret).includes(t("update.blocker.other")))
    assert.ok(!updateBlocker(t, secret).includes(secret))
  }
})

test("release validation never quotes arbitrary file contents or untrusted expectations", () => {
  for (const t of translations) {
    const file = { reason: "unreadable", found: secret, wanted: secret }
    assert.equal(releaseFileProblem(t, file), t("releases.unreadable"))
    assert.equal(releaseFileProblem(t, { ...file, reason: "arch" }), t("error.badReleaseFile"))
    assert.equal(releaseFileProblem(t, { ...file, reason: "constructor" }), t("error.badReleaseFile"))
    const arch = releaseFileProblem(t, { ...file, reason: "arch", wanted: "x64" })
    assert.match(arch, /x64/)
    assert.ok(!arch.includes(secret))
  }
})

test("sync support details contain distinct installer IDs and known authorities only", () => {
  const id = "v2.0.3.8-beta.1:AmneziaGeo-2.0.3.8-android-arm64.apk"
  const peer = "example.test:7443"
  assert.equal(syncAdvice("check", [id, id, secret, "unrelated.host", peer], [peer, secret]), ["check", id, peer].join("\n"))
})
