import { RequestProblem } from "@/components/RequestProblem"
import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import type { StoreStatus } from "@/api/clientUpdates"
import { useFailure } from "@/api/failure"
import { ReleaseStorage } from "@/components/ReleaseStorage"
import { ReleaseList } from "@/components/ReleaseList"
import { DownloadToken } from "@/components/ReleaseToken"
import { SyncSettings } from "@/components/ReleaseSync"
import { useReleaseSync } from "@/api/releaseSync"
import { Flag, Part, Shown } from "@/components/fields"
import { field, label, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import { copyText } from "@/qr"
import { http, releases } from "./http"

export function Home() {
  const t = useText()
  const status = useQuery({
    queryKey: ["updates-status"],
    queryFn: async () => (await http.get<StoreStatus>("/status")).data,
  })
  const failed = useFailure(status)
  const sync = useReleaseSync()
  const { change } = sync
  const [copied, setCopied] = useState(false)
  const current = sync.status.data
  const url = `${window.location.origin}${releases}`

  async function copy() {
    setCopied(await copyText(url))
  }

  return (
    <div className="mt-4 flex flex-col gap-4">
      <Part title={t("updates.server")}>
        {current?.available && <Flag
          id="client-updates-linked-only"
          caption={t("clientUpdates.linkedOnly")}
          value={current.linkedOnly}
          disabled={change.isPending || sync.status.isError || current.running}
          onChange={(linkedOnly) => change.mutate({ automatic: current.automatic, linkedOnly })}
        />}
        <fieldset disabled={!current || current.linkedOnly} className="min-w-0 sm:col-span-2">
          <label className={label} htmlFor="updates-address">
            {t("updates.address")}
          </label>
          <div className="mt-1 flex gap-2">
            <input id="updates-address" value={url} readOnly className={`min-w-0 flex-1 ${field}`} />
            <button type="button" className={secondary} onClick={() => void copy()}>
              {copied ? t("clientUpdates.copied") : t("clientUpdates.copy")}
            </button>
          </div>
        </fieldset>
        <DownloadToken sync={sync} disabled={false} />

        <div className="sm:col-span-2">
          <Shown id="updates-directory" caption={t("clientUpdates.directory")} value={status.data?.directory ?? ""} />
          {status.data !== undefined && <ReleaseStorage status={status.data} />}
          {failed !== null && <div className="mt-1 text-xs text-alarm"><RequestProblem error={failed} /></div>}
        </div>
      </Part>

      <SyncSettings disabled={false} sync={sync} />

      <div className="mt-5">
        <ReleaseList may />
      </div>
    </div>
  )
}
