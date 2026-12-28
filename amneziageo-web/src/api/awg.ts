import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { client } from "./client"

interface AwgState {
  running: boolean
  settled: boolean
}

const key = ["awg"]

export function useAwg(enabled: boolean) {
  return useQuery({
    queryKey: key,
    queryFn: async ({ signal }) => (await client.get<AwgState>("/panel/awg", { signal })).data,
    refetchInterval: 5000,
    enabled,
  })
}

export function useSetAwg() {
  const queries = useQueryClient()

  return useMutation({
    mutationKey: ["power", "amnezia"],
    mutationFn: async (running: boolean) => (await client.put<AwgState>("/panel/awg", { running }, { timeout: 90000 })).data,
    onMutate: () => queries.cancelQueries({ queryKey: key }),
    onSuccess: async (state) => {
      await queries.cancelQueries({ queryKey: key })
      queries.setQueryData(key, state)
    },
    onSettled: async (_state, error) => {
      await Promise.all([
        error && queries.invalidateQueries({ queryKey: key }),
        queries.invalidateQueries({ queryKey: ["components"] }),
        queries.invalidateQueries({ queryKey: ["overview"] }),
        queries.invalidateQueries({ queryKey: ["services"] }),
        queries.invalidateQueries({ queryKey: ["configs"] }),
        queries.invalidateQueries({ queryKey: ["clients"] }),
      ])
    },
  })
}
