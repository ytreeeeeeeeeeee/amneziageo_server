import test from "node:test"
import assert from "node:assert/strict"
import { fileURLToPath } from "node:url"
import { createElement as element } from "react"
import { renderToStaticMarkup } from "react-dom/server"
import { Provider } from "react-redux"
import { configureStore } from "@reduxjs/toolkit"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { createServer } from "vite"

test("backup rows show snapshot time and restoration version only", async () => {
  const vite = await createServer({
    root: fileURLToPath(new URL("../", import.meta.url)),
    server: { middlewareMode: true, hmr: false, watch: null },
    optimizeDeps: { noDiscovery: true },
  })
  try {
    globalThis.document = { baseURI: "http://localhost/" }
    globalThis.window = { location: new URL(document.baseURI), matchMedia: () => ({ matches: false }) }
    const { UpdateBackupCard } = await vite.ssrLoadModule("/src/components/UpdateBackupCard.tsx")
    const backup = {
      id: "20261221-190502-database.a12345", createdAt: "2026-12-21T19:05:02Z", installedAt: "2026-12-21T19:08:00Z",
      from: "2.0.2.18", to: "2.0.3.1", bytes: 1216512, canRollback: true,
    }

    function render(language, manage, items) {
      const store = configureStore({ reducer: () => ({ ui: { language } }) })
      const client = new QueryClient()
      client.setQueryData(["update-backups"], { items, busy: false })
      return renderToStaticMarkup(element(Provider, { store },
        element(QueryClientProvider, { client }, element(UpdateBackupCard, { manage }))))
    }

    const html = render("ru", true, [backup])
    assert.equal(html.match(/<dt /g)?.length, 3)
    assert.ok(html.includes(backup.createdAt))
    assert.ok(!html.includes(backup.installedAt))
    assert.ok(html.includes(backup.from))
    assert.ok(!html.includes(backup.to))
    assert.ok(html.includes("Версия для восстановления"))
    assert.ok(html.includes("Откатить"))
    assert.ok(html.includes("Удалить"))

    const legacy = render("en", false, [{ ...backup, createdAt: undefined, from: null, canRollback: false }])
    assert.ok(legacy.includes(backup.installedAt))
    assert.ok(legacy.includes("Version to restore"))
    assert.ok(legacy.includes("Unknown"))
    assert.ok(!legacy.includes(backup.to))
    assert.ok(!legacy.includes("<button"))
  } finally {
    delete globalThis.window
    delete globalThis.document
    await vite.close()
  }
})
