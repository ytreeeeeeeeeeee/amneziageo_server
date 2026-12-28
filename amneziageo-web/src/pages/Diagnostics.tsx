import { RequestProblem } from "@/components/RequestProblem"
import { Link, useSearchParams } from "react-router-dom"
import { useInstallation } from "@/api/components"
import { scopes } from "@/api/scopes"
import { useJournal, useJournalSettings, useSaveJournalSettings, useVersions } from "@/api/diagnostics"
import { tunnelAddressConflictText } from "@/api/tunnelAddressConflict"
import type { JournalEntry } from "@/api/diagnostics"
import { AdminDetails } from "@/components/AdminDetails"
import { CheckSpinner } from "@/components/CheckSpinner"
import { diagnosticLink, diagnosticTab, diagnosticTabs } from "@/components/diagnosticTabs"
import { Pick } from "@/components/fields"
import { HostBootStatus } from "@/components/HostBootStatus"
import { ServiceStatus } from "@/components/ServiceStatus"
import { Tabs } from "@/components/Tabs"
import { SortCaption } from "@/components/Rows"
import { SortControl } from "@/components/SortControl"
import { ariaSort, useOrder, useSorted } from "@/components/sort"
import { card, secondary } from "@/components/styles"
import { useLanguage, useText } from "@/i18n"
import { AccessHead, AccessLog } from "@/pages/AccessLog"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"
import { useAbove, wideQuery } from "@/theme/width"

const loud = new Set(["Warning", "Error", "Critical"])
const levels = ["Trace", "Debug", "Information", "Warning", "Error", "Critical"]

export function Diagnostics() {
  const t = useText()
  const [params, setParams] = useSearchParams()
  const { embedded, pending } = useInstallation()
  const user = useAppSelector((state) => state.auth.user)
  const tabs = diagnosticTabs(holds(user, scopes.readState), holds(user, scopes.manageAccess), embedded("amnezia"))
  const active = diagnosticTab(params, tabs)
  const reference = params.get("entry")

  if (pending && (params.get("tab") ?? params.get("log")) === "connections") {
    return <p className="mt-4 text-sm text-muted" role="status">{t("page.loading")}</p>
  }

  function showAll() {
    const next = new URLSearchParams(diagnosticLink(params, "events"))
    next.delete("entry")
    next.delete("level")
    setParams(next)
  }

  return (
    <>
      <Tabs wrap items={tabs.map((tab) => ({
        to: diagnosticLink(params, tab),
        label: t(tab === "services" ? "services.title" : `diagnostics.${tab}`),
        active: active === tab,
      }))} />
      {active === "services" && <ServiceStatus />}
      {active === "boot" && <HostBootStatus />}
      {active === "events" && (
        <div className="mt-4 flex min-w-0 flex-col gap-4">
          {reference === null && embedded("amnezia") && <AddressConflicts />}
          <Events reference={reference} showAll={showAll} />
        </div>
      )}
      {active === "connections" && (
        <div className="mt-4 flex min-w-0 flex-col gap-4">
          <AccessHead />
          <AccessLog />
        </div>
      )}
    </>
  )
}

function RecordingLevel() {
  const t = useText()
  const settings = useJournalSettings()
  const save = useSaveJournalSettings()

  return (
    <Pick
      id="journal-minimum"
      caption={<span className="flex items-center gap-2">{t("diagnostics.minimum")}{save.isPending && <CheckSpinner />}</span>}
      disabled={!settings.data || save.isPending}
      value={save.isPending ? save.variables : settings.data?.minimumLevel ?? ""}
      onChange={(value) => save.mutate(value)}
      note={(settings.isError || save.isError) && (
        <div className="mt-1 text-sm text-alarm" role="alert"><RequestProblem error={save.error ?? settings.error} /></div>
      )}
    >
      {!settings.data && <option value="" />}
      {levels.map((level) => <option key={level}>{level}</option>)}
    </Pick>
  )
}

function AddressConflicts() {
  const t = useText()
  const user = useAppSelector((state) => state.auth.user)
  const mayEdit = holds(user, scopes.readState) && holds(user, scopes.manageRouting)
  const { data, isError } = useVersions()
  const conflicts = data?.addressConflicts ?? []

  if (isError) {
    return <p role="alert" className="text-sm text-alarm">{t("diagnostics.conflictsFailed")}</p>
  }
  if (conflicts.length === 0) {
    return null
  }

  return (
    <div className={`px-4 py-3 ${card}`}>
      <div className="text-sm font-semibold text-ink-soft">{t("diagnostics.addressConflicts")}</div>
      <p role="alert" className="mt-2 text-sm text-alarm">
        {t("diagnostics.overlap")} {t(mayEdit ? "diagnostics.checkRoutes" : "diagnostics.askAdmin")}
      </p>
      <AdminDetails text={[t("diagnostics.resolve"), ...conflicts
        .filter(({ range, otherRange }) => [range, otherRange].every((value) => /^[\da-f:.]+(?:\/\d{1,3})?$/i.test(value)))
        .map(({ range, otherRange }) => range + " / " + otherRange)].join("\n")}>
        {conflicts.map((conflict, index) => (
          <span className="block wrap-anywhere" key={index}>{tunnelAddressConflictText(t, conflict)}</span>
        ))}
      </AdminDetails>
      {mayEdit && <Link className="text-sm text-brand-ink hover:underline" to="/routing/channels">{t("routing.linkedServers")}</Link>}
    </div>
  )
}

function Events({ reference, showAll }: { reference: string | null; showAll: () => void }) {
  const t = useText()
  const language = useLanguage()
  const [params, setParams] = useSearchParams()
  const wanted = params.get("level") ?? ""
  const level = reference === null && levels.includes(wanted) ? wanted : ""
  const journal = useJournal(reference, level)

  function filter(value: string) {
    const next = new URLSearchParams(diagnosticLink(params, "events"))
    if (value) {
      next.set("level", value)
    } else {
      next.delete("level")
    }
    setParams(next, { replace: true })
  }

  const roomy = useAbove(wideQuery)
  const { order, toggle, choose, direct } = useOrder()

  const heads = [
    { key: "time", caption: t("diagnostics.time"), pad: "px-4", sort: (entry: JournalEntry) => Date.parse(entry.time) },
    {
      key: "level",
      caption: t("diagnostics.level"),
      pad: "px-2",
      sort: (entry: JournalEntry) => (levels.includes(entry.level) ? levels.indexOf(entry.level) : null),
    },
    {
      key: "source",
      caption: t("diagnostics.source"),
      pad: "px-2",
      sort: (entry: JournalEntry) => entry.category.split(".").at(-1) ?? entry.category,
    },
    { key: "message", caption: t("diagnostics.message"), pad: "px-4", sort: (entry: JournalEntry) => entry.message },
  ]

  const chosen = heads.find((head) => head.key === order?.key)
  const entries = useSorted(journal.data ?? [], chosen?.sort, order)

  return (
    <div className={card}>
      <div className="@container flex flex-wrap items-center justify-between gap-2 border-b border-line px-4 py-3">
        <span className="text-sm font-semibold text-ink-soft">{t(reference === null ? "diagnostics.log" : "diagnostics.entry")}</span>
        {reference === null
          ? (
            <div className="grid w-full min-w-0 items-start gap-3 @min-[35rem]:grid-cols-[minmax(0,1fr)_minmax(0,1fr)_auto] @2xl:w-[36rem]">
              <RecordingLevel />
              <Pick id="journal-display" caption={t("diagnostics.filterLevel")} value={level} onChange={filter}>
                <option value="">{t("diagnostics.allLevels")}</option>
                {levels.map((name) => <option key={name}>{name}</option>)}
              </Pick>
              <button type="button" onClick={() => void journal.refetch()} className={`@min-[35rem]:mt-5 ${secondary}`}>{t("diagnostics.refresh")}</button>
            </div>
          )
          : <button type="button" onClick={showAll} className={secondary}>{t("diagnostics.allEntries")}</button>}
      </div>

      {journal.isError && <div className="px-4 py-6 text-sm text-alarm" role="alert"><RequestProblem error={journal.error} /></div>}
      {journal.data?.length === 0 && (
        <div className="px-4 py-6 text-sm text-muted">{t(reference !== null ? "diagnostics.entryMissing" : level ? "diagnostics.noMatch" : "diagnostics.empty")}</div>
      )}

      {journal.data && journal.data.length > 0 && (
        <div className="max-h-[60vh] overflow-auto">
          {roomy ? (
            <table className="w-full min-w-[40rem] table-fixed text-left text-xs">
              <colgroup>
                <col className="w-48" />
                <col className="w-24" />
                <col className="w-40" />
                <col />
              </colgroup>
              <thead className="text-faint">
                <tr>
                  {heads.map((head) => (
                    <th
                      key={head.key}
                      aria-sort={ariaSort(head.key, order)}
                      className={`${head.pad} overflow-hidden py-1.5 font-normal whitespace-nowrap`}
                    >
                      <SortCaption caption={head.caption} name={head.key} order={order} toggle={toggle} />
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {entries.map((place) => (
                  <Record key={place.at} entry={place.item} language={language} />
                ))}
              </tbody>
            </table>
          ) : (
            <>
              <div className="border-b border-line px-4 py-3">
                <SortControl options={heads} order={order} choose={choose} direct={direct} fill />
              </div>
              {entries.map((place) => (
                <Note key={place.at} entry={place.item} language={language} />
              ))}
            </>
          )}
        </div>
      )}
    </div>
  )
}

function Note({ entry, language }: { entry: JournalEntry; language: string }) {
  const tone = loud.has(entry.level) ? "text-alarm" : "text-muted"
  const source = entry.category.split(".").at(-1) ?? entry.category

  return (
    <div className="border-t border-line-soft px-4 py-2 text-xs">
      <div className="flex flex-wrap items-center gap-2 text-muted">
        <span>{new Date(entry.time).toLocaleString(language)}</span>
        <span className={tone}>{entry.level}</span>
        <span title={entry.category}>{source}</span>
      </div>
      <div className="mt-1 break-all text-body">
        {entry.message}
        {entry.fault.length > 0 && <div className="text-alarm">{entry.fault}</div>}
      </div>
    </div>
  )
}

function Record({ entry, language }: { entry: JournalEntry; language: string }) {
  const tone = loud.has(entry.level) ? "text-alarm" : "text-muted"
  const source = entry.category.split(".").at(-1) ?? entry.category

  return (
    <tr className="border-t border-line-soft align-top hover:bg-hover">
      <td className="truncate px-4 py-1.5 text-muted">{new Date(entry.time).toLocaleString(language)}</td>
      <td className={`truncate px-2 py-1.5 ${tone}`}>{entry.level}</td>
      <td className="truncate px-2 py-1.5 text-muted" title={entry.category}>
        {source}
      </td>
      <td className="px-4 py-1.5 break-all text-body">
        {entry.message}
        {entry.fault.length > 0 && <div className="text-alarm">{entry.fault}</div>}
      </td>
    </tr>
  )
}
