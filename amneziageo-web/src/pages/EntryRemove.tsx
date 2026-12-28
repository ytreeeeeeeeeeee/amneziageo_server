import { useRemoveEntry } from "@/api/routingEntries"
import type { RoutingEntry } from "@/api/routingEntries"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function EntryRemove({ held, back, cancel, removed }: RemovalControls & { held: RoutingEntry; back: string }) {
  const t = useText()
  const remove = useRemoveEntry()

  return <ConfirmRemoval title={t("rules.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.id} onSuccess={() => removed(back)} />
}
