import test from "node:test"
import assert from "node:assert/strict"
import { InvalidPanelPath, pageFrames, pageReport } from "../src/components/pageReport.ts"
import { en } from "../src/i18n/en.ts"
import { ru } from "../src/i18n/ru.ts"

const specimen = {
  time: "2026-12-19T08:50:25.016Z", route: "/interfaces/:configId/edit",
  panel: "2.0.2.25", server: "2.0.2.24",
}
const secret = "PRIVATE-NOT-FOR-LOGS"
for (const [locale, dictionary] of Object.entries({ en, ru })) {
  const t = (key, values) => dictionary[key].replace(/\{(\w+)\}/g, (_, name) => values[name])
  const report = (error, extra = {}) => pageReport(t, { ...specimen, error, ...extra })

  test(locale + " identifies a malformed panel response and the steps to check it", () => {
    const error = new InvalidPanelPath()
    error.stack = "TypeError: " + secret + "\n" +
      " at " + secret + " (https://example.test/" + secret + "/assets/index-DCa0cO_2.js:13:52)\n" +
      "read@https://example.test/" + secret + "/assets/updates-D9Ad2l-t.js:123:9\n" +
      "at https://example.test/assets/index-abcdefgh.js?token=" + secret + ":22:5"
    const text = report(error)
    for (const value of [...Object.values(specimen), "TypeError", "GET /api/panel",
      t("page.missingPath"), t("page.checkPath"), "ConfigForm", "usePathHolders", "ports.ts"]) {
      assert.ok(text.includes(value))
    }
    assert.doesNotMatch(text, /PRIVATE|https|example\.test|token|\.js:/)
    assert.deepEqual(pageFrames(error), ["index-DCa0cO_2.js:13:52", "updates-D9Ad2l-t.js:123:9"])
  })

  test(locale + " reports the path type for proxies without copying the invalid value", () => {
    for (const [value, type] of [[{ key: secret }, "object"], [[secret], "array"], [null, "null"], [42, "number"]]) {
      const text = report(new InvalidPanelPath(value), { route: "/proxies/:proxyId/edit" })
      assert.ok(text.includes(t("page.invalidPath", { type })))
      assert.ok(text.includes("ProxyForm"))
      assert.doesNotMatch(text, /PRIVATE|ConfigForm/)
    }
  })

  test(locale + " excludes credentials, dynamic requests and unexpected versions", () => {
    const error = Object.assign(new Error(secret), {
      isAxiosError: true, config: { method: "get", url: "/panel?token=" + secret, headers: { Authorization: secret } },
      response: { status: 503, data: secret },
    })
    const text = report(error)
    assert.match(text, /GET \/api\/panel/)
    assert.match(text, /HTTP 503/)
    assert.ok(!text.includes(secret))
    error.config.url = { token: secret }
    assert.ok(!report(error).includes(secret))
    error.config.url = "/subscriptions/" + secret
    const hidden = report(error, { panel: secret, server: secret })
    assert.ok(!hidden.includes(secret))
    assert.ok(hidden.includes(t("page.request", { request: t("page.unknown") })))
  })

  test(locale + " only reports recognized properties and never guesses a request", () => {
    const message = (field) => new TypeError("Cannot read properties of undefined (reading '" + field + "')")
    const release = report(new TypeError("Cannot read properties of null (reading 'tag')"))
    assert.ok(release.includes(t("page.missingProperty", { field: "tag", value: "null" })))
    assert.ok(!release.includes("/api/panel"))
    const text = report(message("replace"))
    assert.ok(text.includes("replace"))
    assert.ok(text.includes("undefined"))
    assert.ok(!text.includes("/api/panel"))
    assert.ok(!report(message(secret)).includes(secret))
    for (const thrown of [null, secret, new Error(secret), { data: secret }, new SyntaxError(secret)]) {
      const detail = report(thrown, { server: undefined })
      assert.ok(!detail.includes(secret))
      assert.ok(detail.includes(t("page.renderAdmin")))
    }
  })
}
