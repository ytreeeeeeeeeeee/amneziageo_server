import { useApiTokens } from "@/api/apiTokens"
import type { Role } from "@/api/roles"
import { useRemoveRole, useRoles } from "@/api/roles"
import { useUsers } from "@/api/users"
import { RemovalLinks } from "@/components/Holders"
import { tokenItems, userItems } from "@/components/members"
import { ConfirmRemoval } from "@/components/FormFooter"
import type { RemovalControls } from "@/components/FormFooter"
import { useText } from "@/i18n"

export function RoleRemove({ held, back, cancel, removed }: RemovalControls & { held: Role; back: string }) {
  const t = useText()
  const remove = useRemoveRole()
  const catalog = useRoles()
  const team = (useUsers(true).data ?? []).filter((one) => one.role === held.name)
  const mine = (useApiTokens().data ?? []).filter((one) => one.role === held.name)

  return <ConfirmRemoval title={t("roles.removeTitle", { name: held.name })} mutation={remove} onCancel={cancel}
    target={held.name} onSuccess={() => removed(back)}>
    <RemovalLinks caption={t("roles.users")} items={userItems(team, catalog.data?.roles ?? [], t("role.none"))} />
    <RemovalLinks caption={t("roles.tokens")} items={tokenItems(mine)} />
  </ConfirmRemoval>
}
