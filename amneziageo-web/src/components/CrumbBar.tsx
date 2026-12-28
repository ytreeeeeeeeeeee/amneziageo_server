import { useContext, useEffect, useMemo, useState } from "react"
import type { ReactNode } from "react"
import { Link, useLocation } from "react-router-dom"
import { Held } from "@/components/crumbs"
import type { Crumb } from "@/components/crumbs"
import { scopes } from "@/api/scopes"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { useText } from "@/i18n"
import { useAbove, wideQuery } from "@/theme/width"

export function CrumbsHolder({ children }: { children: ReactNode }) {
  const [head, setHead] = useState<Crumb[]>([])
  const [tail, setTail] = useState<Crumb[]>([])
  const value = useMemo(() => ({ head, tail, putHead: setHead, putTail: setTail }), [head, tail])

  return <Held.Provider value={value}>{children}</Held.Provider>
}

export function Crumbs() {
  const t = useText()
  const { head, tail } = useContext(Held)
  const { pathname } = useLocation()
  const wide = useAbove(wideQuery)
  const overview = useAppSelector((s) => holds(s.auth.user, scopes.readState))
  const home: Crumb[] = pathname === "/" || !overview ? [] : [{ label: t("nav.overview"), to: "/" }]
  const items = [...home, ...head, ...tail]
  const inSettings = head[0]?.to === "/settings"
  const shown = wide || items.length < 3 ? items : items.slice(inSettings ? 1 : -2)
  const root = items[0]
  const last = items.at(-1)?.label

  useEffect(() => {
    if (last === undefined) {
      return
    }

    const before = document.title
    document.title = `${last} · ${t("app.name")}`

    return () => {
      document.title = before
    }
  }, [last, t])

  return (
    <nav aria-label={t("nav.breadcrumbs")} className="flex min-w-0 items-center gap-1.5 text-[13px]">
      {shown.length < items.length && root?.to !== undefined && (
        <>
          <Link to={root.to} aria-label={root.label} className="shrink-0 rounded-md p-1 text-muted hover:bg-active hover:text-ink">
            &hellip;
          </Link>
          <span className="text-faint" aria-hidden>
            /
          </span>
        </>
      )}

      {shown.map((one, at) => (
        <div key={`${at}-${one.label}`} className={`flex min-w-0 items-center gap-1.5 ${inSettings && one.to === "/settings" ? "shrink-0" : ""}`}>
          {at > 0 && (
            <span className="text-faint" aria-hidden>
              /
            </span>
          )}
          <Piece crumb={one} last={at === shown.length - 1} />
        </div>
      ))}
    </nav>
  )
}

function Piece({ crumb, last }: { crumb: Crumb; last: boolean }) {
  if (last || crumb.to === undefined) {
    return <span aria-current={last ? "page" : undefined} className="truncate font-medium text-ink">{crumb.label}</span>
  }

  return (
    <Link to={crumb.to} className="truncate rounded-md p-1 text-muted hover:bg-active hover:text-ink">
      {crumb.label}
    </Link>
  )
}
