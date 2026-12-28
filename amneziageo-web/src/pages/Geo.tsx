import { RequestProblem } from "@/components/RequestProblem"
import { Link, useNavigate, useSearchParams } from "react-router-dom"
import { AdminDetails } from "@/components/AdminDetails"
import { useFailure } from "@/api/failure"
import { useGeoKeys, useGeoSources, useMoveGeoSource, useRestoreGeoDefaults, useUpdateGeo } from "@/api/geo"
import type { GeoSource } from "@/api/geo"
import { scopes } from "@/api/scopes"
import { Move } from "@/components/Move"
import { RowActions } from "@/components/RowActions"
import { Rows } from "@/components/Rows"
import { useOrder } from "@/components/sort"
import { Box, Find } from "@/components/fields"
import { alarmBar, alarmLine, card, secondary } from "@/components/styles"
import { bytes } from "@/format"
import { useLanguage, useText } from "@/i18n"
import type { Text } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export function Geo() {
  const t = useText()
  const language = useLanguage()
  const navigate = useNavigate()
  const user = useAppSelector((s) => s.auth.user)
  const [params, setParams] = useSearchParams()
  const { order } = useOrder("geo")
  const sources = useGeoSources()
  const failed = useFailure(sources)
  const keys = useGeoKeys()
  const move = useMoveGeoSource()
  const updateAll = useUpdateGeo()
  const restore = useRestoreGeoDefaults()
  const may = holds(user, scopes.manageRouting)
  const find = params.get("find") ?? ""
  const all = sources.data ?? []
  const shown = all.filter((one) => matches(one, find))

  function put(key: string, value: string) {
    const kept = new URLSearchParams(params)

    if (value === "") {
      kept.delete(key)
    } else {
      kept.set(key, value)
    }

    setParams(kept, { replace: true })
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <div className="grid gap-3.5 [grid-template-columns:repeat(auto-fit,minmax(210px,1fr))]">
        <Box caption={t("geo.countries")}>
          <div className="text-lg font-semibold text-ink">{keys.data?.countries.length ?? 0}</div>
        </Box>
        <Box caption={t("geo.categories")}>
          <div className="text-lg font-semibold text-ink">{keys.data?.categories.length ?? 0}</div>
        </Box>
      </div>

      {may && (
        <div className="flex flex-wrap items-center justify-end gap-2">
          {restore.isError && <span role="alert" className="text-sm text-alarm"><RequestProblem error={restore.error} /></span>}
          <button type="button" className={secondary} disabled={restore.isPending || updateAll.isPending}
            onClick={() => restore.mutate()}>
            {t(restore.isPending ? "geo.restoringDefaults" : "geo.restoreDefaults")}
          </button>
        </div>
      )}
      <div className={card}>
        {sources.isPending && failed === null && <div className="px-4 py-6 text-sm text-muted">{t("geo.loading")}</div>}
        {failed !== null && (
          <div className={all.length === 0 ? alarmLine : alarmBar}><RequestProblem error={failed} /></div>
        )}
        {sources.isSuccess && all.length === 0 && <div className="px-4 py-6 text-sm text-muted">{t("geo.empty")}</div>}

        {all.length > 0 && (
          <Rows
            name="geo"
            sortDefault
            items={shown}
            drag={may && find === "" ? {
              title: t("rules.drag"),
              disabled: move.isPending,
              onMove: (one, to, up) => void move.mutateAsync({ id: one.id, up, targetId: to.id }).catch(() => undefined),
            } : undefined}
            keyOf={(one) => one.id}
            tools={
              <div className="flex flex-wrap items-center gap-2">
                <Find value={find} onChange={(value) => put("find", value)} className="w-full wide:w-72" />
                {may && (
                  <button
                    type="button"
                    onClick={() => updateAll.mutate()}
                    disabled={updateAll.isPending || restore.isPending}
                    className={`shrink-0 ${secondary}`}
                  >
                    {updateAll.isPending ? t("geo.updating") : t("geo.updateAll")}
                  </button>
                )}
              </div>
            }
            columns={[
              {
                key: "name",
                width: 176,
                caption: t("geo.name"),
                sort: (one) => one.name,
                lead: true,
                body: "font-semibold text-ink",
                cell: (one) => (
                  <>
                    {may ? (
                      <Link to={`/settings/geo/${one.id}/edit`} className="hover:text-brand-ink">
                        {one.name}
                      </Link>
                    ) : (
                      one.name
                    )}
                    {!one.isEnabled && <span className="ml-2 text-xs text-muted">{t("geo.off")}</span>}
                  </>
                ),
              },
              {
                key: "kind",
                width: 104,
                caption: t("geo.kind"),
                sort: (one) => (one.kind === "geoip" ? t("geo.kindIp") : t("geo.kindSite")),
                cell: (one) => (one.kind === "geoip" ? t("geo.kindIp") : t("geo.kindSite")),
              },
              {
                key: "url",
                caption: t("geo.url"),
                sort: (one) => one.url,
                cell: (one) => (
                  <span className="block truncate" title={one.url}>
                    {one.url}
                  </span>
                ),
              },
              {
                key: "entries",
                width: 112,
                caption: t("geo.entries"),
                sort: (one) => (one.entryCount > 0 ? one.entryCount : null),
                cell: (one) => (one.entryCount > 0 ? one.entryCount : ""),
              },
              {
                key: "size",
                width: 112,
                caption: t("geo.size"),
                sort: (one) => (one.size > 0 ? one.size : null),
                cell: (one) => (one.size > 0 ? bytes(t, one.size) : ""),
              },
              {
                key: "updated",
                wrap: true,
                width: 188,
                caption: t("geo.updated"),
                sort: (one) => (one.updatedUtc === null ? null : Date.parse(one.updatedUtc)),
                cell: (one) => (
                  <>
                    {stamp(t, language, one)}
                    {one.lastError.length > 0 && (
                      <div className="text-xs text-alarm">
                        {t(one.updatedUtc ? "geo.stale" : "geo.unavailable")}{" "}
                        {may ? <Link to={`/settings/geo/${one.id}/edit`} className="text-brand-ink hover:underline">
                          {t("geo.review")}
                        </Link> : t("admin.send")}
                        <AdminDetails text={t("geo.admin", { id: one.id })} />
                      </div>
                    )}
                  </>
                ),
              },
              {
                key: "actions",
                width: 128,
                caption: t("geo.actions"),
                tail: true,
                cell: (one) =>
                  may && (
                    <div className="flex items-center justify-end gap-1">
                      <Move
                        first={order !== null || all[0]?.id === one.id || move.isPending}
                        last={order !== null || all.at(-1)?.id === one.id || move.isPending}
                        upTitle={t("geo.up")}
                        downTitle={t("geo.down")}
                        onMove={(up) => void move.mutateAsync({ id: one.id, up }).catch(() => undefined)}
                      />
                      <RowActions
                        title={t("geo.actions")}
                        actions={[
                          { label: t("action.settings"), onPick: () => navigate(`/settings/geo/${one.id}/edit`) },
                        ]}
                      />
                    </div>
                  ),
              },
            ]}
          />
        )}
      </div>
      {updateAll.error && <div role="alert" className="text-sm text-alarm"><RequestProblem error={updateAll.error} /></div>}
      {move.error && <div className="text-sm text-alarm"><RequestProblem error={move.error} /></div>}
    </div>
  )
}

function stamp(t: Text, language: string, source: GeoSource): string {
  return source.updatedUtc === null ? t("geo.never") : new Date(source.updatedUtc).toLocaleString(language)
}

function matches(one: GeoSource, find: string): boolean {
  const query = find.trim().toLowerCase()

  return query === "" || one.name.toLowerCase().includes(query) || one.url.toLowerCase().includes(query)
}
