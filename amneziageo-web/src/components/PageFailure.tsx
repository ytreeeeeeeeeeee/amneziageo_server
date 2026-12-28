import { useState } from "react"
import { matchRoutes, useLocation, useRouteError } from "react-router-dom"
import type { RouteObject } from "react-router-dom"
import { pageFrames, pageReport } from "./pageReport"
import { AdminDetails } from "@/components/AdminDetails"
import { card, primary } from "@/components/styles"
import { useText } from "@/i18n"

export function PageFailure({ routes, server }: { routes: RouteObject[]; server?: string }) {
  const t = useText()
  const error = useRouteError()
  const { pathname } = useLocation()
  const [time] = useState(() => new Date().toISOString())
  const matches = matchRoutes(routes, pathname) ?? []
  const route = matches.map(({ route }) => route.path).filter(Boolean).join("/")
  const stack = pageFrames(error)
  const report = pageReport(t, {
    time, route: "/" + route.replace(/^\/+/, ""), panel: import.meta.env.VITE_PANEL_VERSION, server, error,
  })

  return (
    <main className="px-4 py-4 sm:px-5 sm:pt-16">
      <section role="alert" className={`${card} mx-auto grid max-w-[1240px] min-w-0 grid-cols-1 gap-x-6 gap-y-3 p-4 text-sm wrap-anywhere text-ink sm:p-5 lg:grid-cols-[minmax(0,1fr)_auto]`}>
        <h1 className="text-base font-semibold">{t("page.renderFailed")}</h1>
        <p className="max-w-prose">{t("page.renderAdvice")}</p>
        <button type="button" className={`${primary} w-full sm:w-auto sm:justify-self-start lg:col-start-2 lg:row-start-1 lg:row-span-2 lg:self-center lg:max-w-72`} onClick={() => window.location.reload()}>
          {t("update.reloadPanel")}
        </button>
        <div className="lg:col-span-2">
          <AdminDetails text={report}>
            {stack.length > 0 && (
              <details className="mt-2 text-xs">
                <summary className="cursor-pointer text-brand-ink">{t("page.stack")}</summary>
                <code className="mt-1 block whitespace-pre-wrap wrap-anywhere select-text">{stack.join("\n")}</code>
              </details>
            )}
          </AdminDetails>
        </div>
      </section>
    </main>
  )
}
