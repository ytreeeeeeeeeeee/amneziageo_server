import { RequestProblem } from "@/components/RequestProblem"
import { useRef, useState } from "react"
import { reason } from "@/api/auth"
import { useRoutingApply, useRoutingExport, useRoutingImport } from "@/api/exchange"
import type { ExchangeAnswer, ExchangeIssue, ExchangePlan } from "@/api/exchange"
import { Glyph } from "@/components/Glyph"
import { Help } from "@/components/fields"
import { card, primary, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { Text } from "@/i18n"
export function RoutingExchange({ may }: { may: boolean }) {
  const t = useText()
  const take = useRoutingExport()
  const read = useRoutingImport()
  const put = useRoutingApply()
  const picker = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [plan, setPlan] = useState<ExchangePlan | null>(null)
  const failed = take.error ?? read.error ?? put.error

  function go(picked: File) {
    setFile(picked)
    setPlan(null)
    put.reset()
    take.reset()
    void read
      .mutateAsync({ file: picked })
      .then(setPlan)
      .catch(() => undefined)
  }

  function reset() {
    setFile(null)
    setPlan(null)
    read.reset()
    put.reset()
  }

  return (
    <div className={`mt-4 flex flex-col gap-3 p-4 ${card}`}>
      <div className="flex items-center gap-2 text-sm font-medium text-ink">
        <Glyph name="fork" />
        {t("exchange.title")}
        <Help text={t("exchange.about")} />
      </div>

      {put.isSuccess ? (
        <>
          <div className="text-sm font-semibold text-ink">{t(put.data.refused.length > 0 || put.data.detached.length > 0 ? "exchange.partial" : "exchange.done")}</div>
          <Answer answer={put.data} t={t} />
          <div className="flex flex-wrap gap-2">
            <button type="button" className={secondary} onClick={reset}>
              {t("exchange.close")}
            </button>
          </div>
        </>
      ) : plan !== null && file !== null ? (
        <>
          <div className="text-sm font-semibold text-ink">{t("exchange.plan")}</div>
          <div className="flex flex-wrap items-baseline gap-x-3 text-sm">
            <span className="truncate text-ink" title={file.name}>
              {file.name}
            </span>
            <span className="text-muted">
              {t("exchange.file", {
                rules: plan.doc.rules.length,
                entries: plan.doc.entries.length,
                presets: plan.doc.presets.length,
                sources: plan.doc.sources.length,
              })}
            </span>
          </div>
          <Plan plan={plan} t={t} />
          <div className="flex flex-wrap gap-2">
            <button
              type="button"
              className={primary}
              disabled={put.isPending}
              onClick={() => void put.mutateAsync({ file }).catch(() => undefined)}
            >
              {put.isPending ? t("exchange.busy") : t("exchange.apply")}
            </button>
            <button type="button" className={secondary} disabled={put.isPending} onClick={reset}>
              {t("exchange.cancel")}
            </button>
          </div>
        </>
      ) : (
        <div className="flex flex-wrap gap-2">
          <button type="button" className={primary} disabled={take.isPending} onClick={() => take.mutate()}>
            {take.isPending ? t("exchange.busy") : t("exchange.export")}
          </button>
          {may && (
            <button type="button" className={secondary} disabled={read.isPending} onClick={() => picker.current?.click()}>
              {t("exchange.pick")}
            </button>
          )}
        </div>
      )}

      <input
        ref={picker}
        type="file"
        accept=".json,application/json"
        className="hidden"
        onChange={(event) => {
          const picked = event.target.files?.[0]
          event.target.value = ""
          if (picked !== undefined) {
            go(picked)
          }
        }}
      />

      {failed !== null && <div role="alert" className="text-sm text-alarm"><RequestProblem error={failed} /></div>}
    </div>
  )
}

function Plan({ plan, t }: { plan: ExchangePlan; t: Text }) {
  const added = [
    ...(plan.newBalancers ?? []).map((name) => t("exchange.itemBalancer", { name })),
    ...plan.newEntries.map((name) => t("routing.entryItem", { name })),
    ...plan.newRules.map((name) => t("exchange.itemRule", { name })),
    ...plan.newPresets.map((name) => t("exchange.itemPreset", { name })),
    ...plan.newSources.map((name) => t("exchange.itemSource", { name })),
  ]
  const replaced = [
    ...(plan.replacedBalancers ?? []).map((name) => t("exchange.itemBalancer", { name })),
    ...plan.replacedEntries.map((name) => t("routing.entryItem", { name })),
    ...plan.replacedRules.map((name) => t("exchange.itemRule", { name })),
    ...plan.replacedPresets.map((name) => t("exchange.itemPreset", { name })),
    ...plan.replacedSources.map((name) => t("exchange.itemSource", { name })),
  ]

  return (
    <div className="grid gap-4 wide:grid-cols-2">
      <div className="flex flex-col gap-1.5 text-sm">
        <div className="font-semibold text-ink">{t("exchange.added")}</div>
        {added.length === 0 ? (
          <div className="text-muted">{t("exchange.none")}</div>
        ) : (
          added.map((one, at) => (
            <div key={at}>{one}</div>
          ))
        )}
        <div className="mt-2 font-semibold text-ink">{t("exchange.replaced")}</div>
        {replaced.length === 0 ? (
          <div className="text-muted">{t("exchange.none")}</div>
        ) : (
          replaced.map((one, at) => (
            <div key={at}>{one}</div>
          ))
        )}
      </div>
      <div className="flex flex-col gap-1.5 text-sm">
        <div className="font-semibold text-ink">{t("exchange.rest")}</div>
        <div className="text-muted">{t("exchange.restNote")}</div>
        {(plan.detached.length > 0 || plan.missingOutbounds.length > 0 || plan.missingClients.length > 0) && (
          <div className="mt-2 wrap-anywhere rounded-lg bg-warn-soft px-3 py-2 text-[13px] text-warn">
            <div className="font-semibold">{t("exchange.detached")}</div>
            {plan.detachedRules?.map((name) => <div key={name}>{t("routing.entryItem", { name })}</div>)}
            {plan.missingOutbounds.length > 0 && <div>{t("exchange.missingServers", { names: plan.missingOutbounds.join(", ") })}</div>}
            {plan.missingClients.length > 0 && <div>{t("exchange.missingClients", { names: plan.missingClients.join(", ") })}</div>}
          </div>
        )}
      </div>
    </div>
  )
}

function Answer({ answer, t }: { answer: ExchangeAnswer; t: Text }) {
  return (
    <div className="flex flex-col gap-2 text-sm">
      <AnswerRow head={t("exchange.took")} lines={answer.added} />
      <AnswerRow head={t("exchange.swapped")} lines={answer.replaced} />
      {answer.refused.length > 0 && (
        <div role="alert" className="wrap-anywhere text-alarm">
          {t("exchange.refused", { count: answer.refused.length })}
          {answer.issues?.map((one, index) => <div key={index}>{refusal(one, t)}</div>)}
        </div>
      )}
      {answer.detached.length > 0 && (
        <div className="wrap-anywhere text-warn">
          {t("exchange.still")}
          {answer.detachedRules?.map((name) => <div key={name}>{t("routing.entryItem", { name })}</div>)}
        </div>
      )}
    </div>
  )
}

function refusal(issue: ExchangeIssue, t: Text) {
  const keys = {
    "routing entry": "routing.entryItem", "traffic rule": "exchange.itemRule",
    balancer: "exchange.itemBalancer", preset: "exchange.itemPreset", source: "exchange.itemSource",
  } as const
  const label = Object.hasOwn(keys, issue.kind) ? t(keys[issue.kind], { name: issue.name }) : t("exchange.fileItem")
  const hint = issue.code === "default-policy-invalid" ? "exchange.badDefault"
    : issue.code === "duplicate-traffic-rule" ? "exchange.duplicateRule"
    : reason(issue.code)
  return label + ". " + t(hint === "error.failed" ? "exchange.checkItem" : hint)
}

function AnswerRow({ head, lines }: { head: string; lines: string[] }) {
  if (lines.length === 0) {
    return null
  }

  return (
    <div className="flex flex-col gap-0.5">
      <div className="font-semibold text-ink">{head}</div>
      {lines.map((one) => (
        <div key={one} className="text-body">
          {one}
        </div>
      ))}
    </div>
  )
}
