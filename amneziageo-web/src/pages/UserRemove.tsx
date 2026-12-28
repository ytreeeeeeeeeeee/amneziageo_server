import { useRemoveUser } from "@/api/users"
import type { User } from "@/api/users"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function UserRemove({ held, back, cancel, removed }: RemovalControls & { held: User; back: string }) {
  const t = useText()
  const remove = useRemoveUser()

  return <ConfirmRemoval title={t("users.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.name} onSuccess={() => removed(back)}>
    {held.displayName !== held.name && (
      <div>{held.displayName}</div>
    )}
  </ConfirmRemoval>
}
