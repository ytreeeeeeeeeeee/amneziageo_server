import { RuleRemove } from "@/pages/RuleRemove"
import { Navigate, useLocation, useNavigate, useParams } from "react-router-dom"
import { trafficDraft, useAddTrafficRule, useChangeTrafficRule, useFreshTrafficRule, useTrafficRules } from "@/api/trafficRules"
import { complaint } from "@/api/auth"
import { RuleForm } from "@/components/RuleForm"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import type { RoutingPageState } from "@/components/routingReturn"
import { useText } from "@/i18n"
import { useSpot } from "@/store/spots"

export function RulePage() {
  const { ruleId } = useParams()
  return ruleId === undefined ? <NewRule /> : <HeldRule ruleId={Number(ruleId)} />
}

function useAddressReturn() {
  const navigate = useNavigate()
  const back = useSpot("/routing/addresses")
  const returning = (useLocation().state as RoutingPageState | null)?.entryReturn

  return (added?: number) => {
    if (returning) {
      const ruleIds = added !== undefined && !returning.draft.ruleIds.includes(added) ? [...returning.draft.ruleIds, added] : returning.draft.ruleIds
      navigate(returning.to, { state: { entryResume: { ...returning.draft, ruleIds } } satisfies RoutingPageState })
    } else {
      navigate(back)
    }
  }
}

function NewRule() {
  const t = useText()
  const back = useAddressReturn()
  const navigate = useNavigate()
  const fresh = useFreshTrafficRule()
  useTrafficRules()
  const [revision, restart] = useEditorRevision()
  const add = useAddTrafficRule()
  const returning = (useLocation().state as RoutingPageState | null)?.entryReturn
  useTail([{ label: t("routing.newAddressSet") }])

  if (fresh.data === undefined) {
    return <div className="mt-4 text-sm text-muted">{t(fresh.error ? complaint(fresh.error) : "rules.loading")}</div>
  }

  return <RuleForm key={revision} start={{ ...fresh.data, dnsMode: fresh.data.dnsMode ?? "default", dnsMembers: fresh.data.dnsMembers ?? {} }} returning={returning} pending={add.isPending} error={add.error}
    onSave={(draft, leave) => void add.mutateAsync(draft).then((made) => leave(() => navigate(`/routing/addresses/${made.data.id}/edit`, { replace: true, state: { entryReturn: returning } }))).catch(() => undefined)} onCancel={() => { add.reset(); restart() }} onClose={() => back()} />
}

function HeldRule({ ruleId }: { ruleId: number }) {
  const t = useText()
  const back = useAddressReturn()
  const rules = useTrafficRules()
  const change = useChangeTrafficRule()
  const [revision, restart] = useEditorRevision()
  const returning = (useLocation().state as RoutingPageState | null)?.entryReturn
  const held = rules.data?.find((one) => one.id === ruleId)
  useTail(held === undefined ? [] : [{ label: held.name }])

  if (held === undefined) {
    return rules.data === undefined ? <div className="mt-4 text-sm text-muted">{t("rules.loading")}</div> : <Navigate to="/routing/addresses" replace />
  }

  return <RuleForm key={`${held.id}:${revision}`} start={trafficDraft(held)} self={held.id} returning={returning} pending={change.isPending} error={change.error}
    onSave={(draft) => void change.mutateAsync({ id: held.id, draft }).then(restart).catch(() => undefined)} onCancel={() => { change.reset(); restart() }}
    onClose={() => back(held.id)} removal={(controls) => <RuleRemove {...controls} held={held} />} />
}
