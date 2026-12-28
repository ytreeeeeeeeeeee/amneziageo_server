import test from "node:test"
import assert from "node:assert/strict"
import { dnsNotice } from "../src/components/dnsNotice.ts"
import { en } from "../src/i18n/en.ts"
import { ru } from "../src/i18n/ru.ts"

const failure = {
  source: { kind: "entry", id: 8, name: "Streaming" },
  severity: "warning",
  detail: "timeout at https://user:SECRET@10.0.0.1",
  servers: ["10.0.0.1:53", "https://[fd00::1]:443/SECRET", "tls://1.1.1.1:853", "https://login:SECRET@9.9.9.9", "SECRET"],
  journalReference: "b5e5e2c6-53f8-4a2d-b65b-55670c0637af",
}

for (const [locale, dictionary] of Object.entries({ en, ru })) {
  const t = (key, values) => dictionary[key].replace(/\{(\w+)\}/g, (_, k) => values[k])
  test(locale + ": DNS checks on older servers hide raw failures and support a safe admin handoff", () => {
    const message = dnsNotice(t, failure, false, false)
    assert.equal(message.edit, null)
    assert.equal(message.journal, null)
    assert.equal(message.text, t("dns.routeWarning") + " " + t("dns.askAdmin"))
    assert.ok(message.admin.includes(t("dns.routeVerify")))
    assert.ok(message.admin.includes("10.0.0.1:53, https://[fd00::1]:443, tls://1.1.1.1:853"))
    assert.ok(message.admin.includes(failure.journalReference))
    assert.doesNotMatch(JSON.stringify(message), /SECRET|timeout/)
  })

  test(locale + ": the DNS action opens the source editor, with independent journal permission", () => {
    for (const [kind, page] of Object.entries({ entry: "rules", rule: "addresses", outbound: "channels", balancer: "balancers" })) {
      const current = { ...failure, source: { kind, id: 24, name: "test" } }
      const editable = dnsNotice(t, current, true, false)
      assert.equal(editable.edit, "/routing/" + page + "/24/edit")
      assert.equal(editable.journal, null)
      const logs = dnsNotice(t, current, false, true)
      assert.equal(logs.edit, null)
      assert.equal(logs.journal, "/settings/diagnostics?entry=" + failure.journalReference)
    }
    const system = dnsNotice(t, { ...failure, source: { kind: "system", id: null, name: "" }, journalReference: null }, true, true)
    assert.equal(system.edit, null)
    assert.equal(system.journal, null)
    assert.ok(system.admin.includes(t("dns.routeCheckSystem")))
  })

  test(locale + ": a broken route is distinct from a missing DNS address or a failed lookup", () => {
    const checks = {
      "outbound-down": ["dns.routeDown", "dns.routeCheckLink"],
      "outbound-off": ["dns.routeOff", "dns.routeEnable"],
      "balancer-off": ["dns.routeOff", "dns.routeEnable"],
      "no-member": ["dns.routeNoMember", "dns.routeCheckMembers"],
      "no-live-member": ["dns.routeNoMember", "dns.routeCheckMembers"],
      "unknown-outbound": ["dns.routeGone", "dns.routeSelect"],
      "no-rule-dns": ["dns.routeMissing", "dns.routeSetDns"],
      "no-default-dns": ["dns.routeMissing", "dns.routeSetDns"],
      "SECRET": ["dns.routeUnavailable", "dns.routeCheckDns"],
    }
    for (const [code, [cause, action]] of Object.entries(checks)) {
      const current = { ...failure, severity: "error", code, journalReference: "SECRET" }
      const message = dnsNotice(t, current, true, true)
      assert.equal(message.text, t(cause) + " " + t(action))
      assert.equal(message.journal, null)
      assert.doesNotMatch(JSON.stringify(message), /SECRET/)
    }
  })
}
