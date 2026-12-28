import { FormValidation } from "@/components/FormValidation"
import { RequestProblem } from "@/components/RequestProblem"
import { useQuery } from "@tanstack/react-query"
import { useEffect, useState } from "react"
import { Link, Navigate, NavLink, Outlet, useLocation, useNavigate } from "react-router-dom"
import { useInstallation } from "@/api/components"
import { scopes } from "@/api/scopes"
import { signOut, whoAmI } from "@/api/auth"
import { useHealth } from "@/api/health"
import { usePanel } from "@/api/panel"
import { queryClient } from "@/api/queryClient"
import { AppSign } from "@/components/AppMark"
import { Crumbs, CrumbsHolder } from "@/components/CrumbBar"
import { Glyph } from "@/components/Glyph"
import { LanguagePicker } from "@/components/LanguagePicker"
import { RestartButton } from "@/components/RestartButton"
import { ServicesAlert } from "@/components/ServicesAlert"
import { ThemeToggle } from "@/components/ThemeToggle"
import { UpdateWatch } from "@/components/UpdateWatch"
import { applicable, here, sections, settings, under } from "@/components/menu"
import { menu, menuItem } from "@/components/styles"
import { useServerEntry } from "@/components/useServerEntry"
import { isLanguageChoice, useText } from "@/i18n"
import type { Text } from "@/i18n"
import { useAbove, wideQuery } from "@/theme/width"
import { useAppDispatch, useAppSelector } from "@/store/hooks"
import { holds, sessionClosed, sessionRestored } from "@/store/authSlice"
import { spotIn, useSpots } from "@/store/spots"
import { languageServed, sidebarSet, sidebarToggled } from "@/store/uiSlice"

const row = "flex items-center gap-2.5 rounded-lg px-2.5 py-2 text-[13.5px]"
const active = "bg-active font-medium text-ink"
const idle = "text-muted hover:bg-nav hover:text-ink"
const column =
  "sticky top-0 flex h-dvh w-56 shrink-0 flex-col gap-5 overflow-y-auto border-r border-line bg-chrome px-3 py-4"
const drawer = "fixed inset-y-0 left-0 z-50 flex w-64 flex-col gap-5 border-r border-line bg-chrome px-3 py-4 shadow-xl"
const glyph = "size-[18px] shrink-0"
const bar =
  "sticky top-0 z-20 flex min-h-14 items-center justify-between gap-3 border-b border-line bg-chrome px-5 py-2"

export function Layout() {
  const t = useText()
  const open = useAppSelector((s) => s.ui.sidebarOpen)
  const user = useAppSelector((s) => s.auth.user)
  const dispatch = useAppDispatch()
  const components = useInstallation()
  const read = holds(user, scopes.readState)
  const { data: account } = useQuery({
    queryKey: ["session-account", user?.name],
    queryFn: whoAmI,
    initialData: user,
    staleTime: Infinity,
    refetchOnWindowFocus: "always",
  })
  useEffect(() => {
    if (account && account.name === user?.name && account !== user) {
      dispatch(sessionRestored(account))
    }
  }, [account, dispatch, user])
  const { pathname } = useLocation()
  const entry = useServerEntry()
  const sectionPath = entry.role && under(pathname, "/settings/servers/peers") ? entry.back : pathname
  const spots = useSpots()
  const health = useHealth()
  const served = usePanel(read).data?.language
  const wide = useAbove(wideQuery)
  const compactSettings = !wide && under(pathname, "/settings")

  useEffect(() => {
    if (served !== undefined && isLanguageChoice(served)) {
      dispatch(languageServed(served))
    }
  }, [dispatch, served])

  useEffect(() => {
    dispatch(sidebarSet(wide))
  }, [dispatch, wide])

  function shut() {
    if (!wide) {
      dispatch(sidebarSet(false))
    }
  }

  useEffect(() => {
    const escape = (event: KeyboardEvent) => {
      if (event.key === "Escape" && !wide) {
        dispatch(sidebarSet(false))
      }
    }

    window.addEventListener("keydown", escape)

    return () => window.removeEventListener("keydown", escape)
  }, [dispatch, wide])

  return (
    <CrumbsHolder>
      <div className="flex min-h-full bg-canvas text-ink">
        {open && !wide && (
          <div className="fixed inset-0 z-40 bg-black/50" onMouseDown={() => dispatch(sidebarSet(false))} />
        )}

        {open && (
          <aside className={wide ? column : drawer}>
            <Link to="/" onClick={shut} className="flex items-center gap-2 rounded-lg px-1.5 py-1 hover:bg-nav">
              <AppSign className="size-5.5 shrink-0" />
              <span className="text-sm font-semibold tracking-[-0.01em] text-ink">{t("app.name")}</span>
            </Link>

            <nav className="flex flex-1 flex-col gap-0.5 overflow-y-auto">
              {sections
                .filter((section) => applicable(section.needs, components))
                .filter((section) => section.scopes.some((scope) => holds(user, scope)))
                .map((section) => (
                  <Link
                    key={section.to}
                    to={spotIn(spots, section.to)}
                    aria-current={under(sectionPath, section.to) ? "page" : undefined}
                    onClick={shut}
                    className={`${row} ${under(sectionPath, section.to) ? active : idle}`}
                  >
                    <Glyph name={section.icon} className={glyph} />
                    {t(section.label)}
                  </Link>
                ))}
            </nav>

            <div className="flex flex-col gap-1.5 border-t border-line pt-3">
              <NavLink to="/about" onClick={shut} className={({ isActive }) => `${row} ${isActive ? active : idle}`}>
                <Glyph name="info" className={glyph} />
                {t("nav.about")}
              </NavLink>
              <div className="px-1 text-xs text-faint">{state(t, health)}</div>
            </div>
          </aside>
        )}

        <div className="flex min-w-0 flex-1 flex-col">
          <header className={`${bar} ${compactSettings ? "flex-wrap gap-y-1" : ""}`}>
            <div className="flex min-w-0 items-center gap-2">
              {!wide && (
                <button
                  type="button"
                  title={t("layout.nav")}
                  aria-label={t("layout.nav")}
                  onClick={() => dispatch(sidebarToggled())}
                  className="rounded-lg p-2 text-muted hover:bg-active hover:text-ink"
                >
                  <Bars />
                </button>
              )}
              {!compactSettings && <Crumbs />}
            </div>

            <div className="flex shrink-0 items-center gap-2">
              <ServicesAlert />
              {read && <RestartButton />}
              <ThemeToggle />
              <UserMenu />
            </div>
            {compactSettings && (
              <div className="min-w-0 basis-full">
                <Crumbs />
              </div>
            )}
          </header>

          <main className="flex flex-1 flex-col p-5">
            <div className={`page-fill mx-auto flex w-full min-w-0 flex-1 flex-col ${pathname === "/clients" ? "" : "max-w-[1240px]"}`}>
              <FormValidation><AvailablePage /></FormValidation>
            </div>
          </main>
        </div>
      </div>
      <UpdateWatch />
    </CrumbsHolder>
  )
}

function AvailablePage() {
  const { pathname: raw } = useLocation()
  const pathname = raw.replace(/\/+$/, "") || "/"
  const user = useAppSelector((state) => state.auth.user)
  const t = useText()
  const catalog = useInstallation()
  const legacy = under(pathname, "/routing/proxies") || under(pathname, "/routing/geo")
  const active = legacy ? undefined : sections.find((section) => under(pathname, section.to))
  const item = here(settings, pathname)
  const needs = item?.needs ?? active?.needs
  const allowed = (!active || active.scopes.some((scope) => holds(user, scope)))
    && (!item || holds(user, item.scope) || (item.or && holds(user, item.or)))
  if (!allowed) {
    return <Navigate to={holds(user, scopes.readState) || holds(user, scopes.manageAccess) ? "/settings" : "/account/password"} replace />
  }
  if (needs && catalog.pending) {
    return <p role="status" className="text-sm text-muted">{t("page.loading")}</p>
  }
  if (!applicable(needs, catalog)) {
    if (catalog.error) {
      return <p role="alert" className="text-sm text-alarm"><RequestProblem error={catalog.error} /></p>
    }
    return <Navigate to={item || !holds(user, scopes.readState) ? "/settings" : "/settings/servers"} replace />
  }
  const embedded = under(pathname, "/proxies") ? "proxy" : under(pathname, "/updates") ? "updates" : null
  if (embedded && pathname !== active?.to && !catalog.embedded(embedded)) {
    return <Navigate to={active?.to ?? "/settings"} replace />
  }
  return <Outlet />
}

function UserMenu() {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const dispatch = useAppDispatch()
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)

  async function leave() {
    setOpen(false)
    await signOut()
    queryClient.clear()
    dispatch(sessionClosed())
    navigate("/login", { replace: true })
  }

  const name = user === null ? "" : user.displayName.length > 0 ? user.displayName : user.name

  return (
    <div className="relative">
      <button
        type="button"
        onClick={() => setOpen(!open)}
        className="flex items-center gap-2 rounded-lg px-1.5 py-1 text-[13px] text-ink-soft hover:bg-active"
      >
        <span className="flex size-7 items-center justify-center rounded-full bg-chip text-xs font-semibold text-chip-ink">
          {name.slice(0, 1).toUpperCase()}
        </span>
        <span className="hidden max-w-40 truncate sm:block">{name}</span>
        <Chevron open={open} />
      </button>

      {open && (
        <>
          <div className="fixed inset-0 z-30" onMouseDown={() => setOpen(false)} />
          <div className={`absolute right-0 z-40 mt-1 w-56 ${menu}`}>
            <div className="border-b border-line-menu px-2.5 pt-1 pb-2">
              <div className="truncate text-[13px] text-ink">{name}</div>
              <div className="truncate text-xs text-faint">{user === null ? "" : user.role}</div>
            </div>

            <div className="border-b border-line-menu px-2.5 py-2">
              <LanguagePicker className="w-full" />
            </div>

            <Link to="/account/password" onClick={() => setOpen(false)} className={`block w-full ${menuItem}`}>
              {t("password.title")}
            </Link>

            <button type="button" onClick={() => void leave()} className={`flex w-full items-center gap-2 ${menuItem}`}>
              <Door />
              {t("layout.signOut")}
            </button>
          </div>
        </>
      )}
    </div>
  )
}

function state(t: Text, health: ReturnType<typeof useHealth>): string {
  if (health.isError) {
    return t("health.silent")
  }

  return health.data ? t("health.version", { version: health.data.version }) : t("health.checking")
}

function Bars() {
  return (
    <svg viewBox="0 0 24 24" className="size-5" fill="none" stroke="currentColor" strokeWidth="1.6">
      <path d="M4 7h16M4 12h16M4 17h16" strokeLinecap="round" />
    </svg>
  )
}

function Chevron({ open }: { open: boolean }) {
  return (
    <svg
      viewBox="0 0 24 24"
      className={`size-4 text-faint ${open ? "-rotate-90" : "rotate-90"}`}
      fill="none"
      stroke="currentColor"
      strokeWidth="1.6"
    >
      <path d="m9 6 6 6-6 6" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  )
}

function Door() {
  return (
    <svg viewBox="0 0 24 24" className="size-4" fill="none" stroke="currentColor" strokeWidth="1.6">
      <path
        d="M15 4h3a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1h-3M10 8l-4 4 4 4M6 12h9"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  )
}
