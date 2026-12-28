import { createContext, useContext, useEffect, useState } from "react"
import type { ReactNode } from "react"
import { createPortal } from "react-dom"
import { Link, Outlet, useLocation } from "react-router-dom"
import { AppMark } from "@/components/AppMark"
import { Tabs } from "@/components/Tabs"
import { Held, useCrumbs } from "@/components/crumbs"
import type { Crumb } from "@/components/crumbs"
import { here, shown } from "@/components/menu"
import type { Item } from "@/components/menu"
import { primary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppDispatch, useAppSelector } from "@/store/hooks"
import { spotIn, useSpots } from "@/store/spots"
import { spotKept } from "@/store/spotsSlice"

// Where a page puts the buttons that stand beside its title.
const Slot = createContext<HTMLElement | null>(null)

// A part of the panel: its title, the button that adds to the list it shows, the tabs of its lists when it has
// several, and the page under them. A page under a list is titled by the first crumb it adds.
export function Sectioned({
  title,
  to,
  items,
  tabbed = false,
  wrapTabs = false,
}: {
  title: TextKey
  to: string
  items: Item[]
  tabbed?: boolean
  wrapTabs?: boolean
}) {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const dispatch = useAppDispatch()
  const spots = useSpots()
  const { tail } = useContext(Held)
  const { pathname, search } = useLocation()
  const [slot, setSlot] = useState<HTMLDivElement | null>(null)
  const open = items.filter((one) => holds(user, one.scope) || (one.or && holds(user, one.or)))
  const tabs = shown(open)
  const now = here(open, pathname)
  const listed = now !== undefined && pathname === now.to
  const tabList = tabbed && listed && now.unlisted !== true
  const add =
    now !== undefined && listed && now.add !== undefined && holds(user, now.add.scope) ? now.add.to : null
  const crumbs: Crumb[] = [{ label: t(title), to: spotIn(spots, to) }]
  if (now !== undefined && now.to !== to) {
    crumbs.push({ label: t(now.label), to: spotIn(spots, now.to) })
  }

  useEffect(() => {
    if (listed) {
      dispatch(spotKept({ path: pathname, search }))
    }
  }, [dispatch, listed, pathname, search])

  const page = listed || now === undefined ? undefined : tail[0]
  useCrumbs(page?.parent ? [page.parent] : crumbs)

  const heading = page?.heading ?? page?.label ?? (now === undefined || tabList ? t(title) : t(now.label))

  return (
    <div>
      <div className="flex items-start justify-between gap-4">
        <div className="flex min-w-0 items-center gap-2">
          <h1 className="min-w-0 truncate text-2xl leading-10 font-semibold tracking-[-0.02em]" title={heading}>
            {heading}
          </h1>
          {listed && !tabList && now.only !== undefined && <AppMark what={now.only} large />}
        </div>
        <div ref={setSlot} className="flex shrink-0 flex-wrap items-center justify-end gap-2">
          {add !== null && (
            <Link to={add} className={`flex h-10 shrink-0 items-center ${primary}`}>
              {t("action.add")}
            </Link>
          )}
        </div>
      </div>

      {tabList && tabs.length > 1 && (
        <Tabs
          wrap={wrapTabs}
          items={tabs.map((one) => ({
            to: spotIn(spots, one.to),
            label: t(one.tabLabel ?? one.label),
            end: one.to === to,
            mark: one.only === undefined ? undefined : <AppMark what={one.only} />,
          }))}
        />
      )}

      <Slot.Provider value={slot}>
        <Outlet />
      </Slot.Provider>
    </div>
  )
}

// Puts the buttons of a page beside its title.
export function HeadActions({ children }: { children: ReactNode }) {
  const slot = useContext(Slot)

  return slot === null ? null : createPortal(children, slot)
}
