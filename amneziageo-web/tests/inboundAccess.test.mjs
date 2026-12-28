import test from "node:test"
import assert from "node:assert/strict"
import { readFile } from "node:fs/promises"
import { execFileSync } from "node:child_process"
import { fileURLToPath } from "node:url"

const root = fileURLToPath(new URL("../", import.meta.url))
execFileSync(process.execPath, [`${root}/node_modules/typescript/bin/tsc`, "-p", "tsconfig.app.json", "--noEmit", "false", "--allowImportingTsExtensions", "false",
  "--rootDir", "src", "--outDir", "node_modules/.tmp/inbound-tests", "--incremental", "true", "--tsBuildInfoFile", "node_modules/.tmp/inbound-tests.tsbuildinfo"], { cwd: root, stdio: "inherit" })
const code = await readFile(new URL("../node_modules/.tmp/inbound-tests/api/inboundAccess.js", import.meta.url), "utf8")
const { accessOf, accessKeys, legacyAccess, accessText } = await import(`data:text/javascript;base64,${Buffer.from(code).toString("base64")}`)

test("server, interface and clients combine without granting everyone", () => {
  const selected = accessOf(["server", "interface", "client:12", "client:37"])
  assert.deepEqual(selected, { inherit: false, all: false, interface: true, server: true, clients: [12, 37] })
  assert.deepEqual(accessKeys(selected), ["interface", "server", "client:12", "client:37"])
})

test("everyone and inheritance replace previous selections", () => {
  assert.deepEqual(accessKeys(accessOf(["server", "client:12", "all"])), ["all"])
  assert.deepEqual(accessKeys(accessOf(["all", "inherit"])), ["inherit"])
  assert.deepEqual(accessKeys(accessOf(["inherit", "client:37"])), ["client:37"])
})

test("removing the last item leaves access closed", () => {
  assert.deepEqual(accessOf([]), { inherit: false, all: false, interface: false, server: false, clients: [] })
})

test("legacy values are displayed without manufacturing an interface restriction", () => {
  assert.deepEqual(accessKeys(legacyAccess("network")), ["all"])
  assert.deepEqual(accessKeys(legacyAccess("server")), ["server"])
  assert.deepEqual(accessKeys(legacyAccess("endpoint")), ["inherit"])
  assert.deepEqual(accessKeys(legacyAccess("off")), [])
})

test("information describes the effective structured permission", () => {
  const text = (key, args) => args ? `${key}:${args.count}` : key
  assert.equal(accessText(text, accessOf(["server", "client:12"]), "network"), "inbound.server · inbound.selected:1")
  assert.equal(accessText(text, accessOf([]), "network"), "inbound.none")
})
