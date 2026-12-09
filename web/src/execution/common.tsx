import { ApiError } from '../shared/api/client'
import type { InstanceStatus } from '../shared/api/contracts'
export const isTerminal = (status: InstanceStatus) => status === 'Completed' || status === 'Cancelled' || status === 'Failed'
export const statusLabel: Record<InstanceStatus, string> = { Running: 'Выполняется', Paused: 'На паузе', Completed: 'Завершён', Cancelled: 'Отменён', Failed: 'Ошибка' }
export function ErrorNotice({ error }: { error: unknown }) {
  if (!error) return null
  return <div role="alert" className="error">{error instanceof ApiError ? <><strong>{error.problem.code}</strong>: {error.message}{error.problem.errors?.map((e, i) => <div key={i}>{e.elementId ?? '—'}: {e.message}</div>)}</> : String(error)}</div>
}
