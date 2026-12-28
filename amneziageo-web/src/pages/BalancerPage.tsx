import { BalancerRemove } from "@/pages/BalancerRemove"
import { Navigate, useLocation, useNavigate, useParams } from "react-router-dom"
import { draftOf, freshBalancer, useAddBalancer, useBalancers, useChangeBalancer } from "@/api/balancers"
import { BalancerForm } from "@/components/BalancerForm"
import { useTail } from "@/components/crumbs"
import { useEditorRevision } from "@/components/EditorExit"
import { useText } from "@/i18n"
import { useRelatedReturn } from "@/components/routingReturn"
import { useSpot } from "@/store/spots"

export function BalancerPage() {
  const { balancerId } = useParams()

  return balancerId === undefined ? <NewBalancer /> : <HeldBalancer balancerId={Number(balancerId)} />
}

function NewBalancer() {
  const t = useText()
  const back = useSpot("/routing/balancers")
  const close = useRelatedReturn(back)
  const add = useAddBalancer()
  const navigate = useNavigate()
  const { state } = useLocation()
  useBalancers()
  const [revision, restart] = useEditorRevision()

  useTail([{ label: t("balancers.newTitle") }])

  return (
    <BalancerForm
      start={freshBalancer}
      pending={add.isPending}
      error={add.error}
      key={revision}
      onSave={(draft, leave) => void add.mutateAsync(draft).then((made) => leave(() => navigate(`/routing/balancers/${made.data.id}/edit`, { replace: true, state }))).catch(() => undefined)}
      onCancel={() => { add.reset(); restart() }}
      onClose={() => close()}
    />
  )
}

function HeldBalancer({ balancerId }: { balancerId: number }) {
  const t = useText()
  const back = useSpot("/routing/balancers")
  const close = useRelatedReturn(back)
  const balancers = useBalancers()
  const change = useChangeBalancer()
  const [revision, restart] = useEditorRevision()
  const all = balancers.data ?? []
  const held = all.find((one) => one.id === balancerId)

  useTail(held === undefined ? [] : [{ label: held.name }])

  if (held === undefined) {
    return balancers.data === undefined ? (
      <div className="mt-4 text-sm text-muted">{t("outbounds.loading")}</div>
    ) : (
      <Navigate to={back} replace />
    )
  }

  return (
    <BalancerForm
      key={`${held.id}:${revision}`}
      start={draftOf(held)}
      self={held.name}
      pending={change.isPending}
      error={change.error}
      onSave={(draft) => void change.mutateAsync({ id: held.id, draft }).then(restart).catch(() => undefined)}
      onCancel={() => { change.reset(); restart() }}
      onClose={() => close({ outbound: held.name })}
      removal={(controls) => <BalancerRemove {...controls} held={held} back={back} />}
    />
  )
}
