import { ApiError } from './api/client.ts'
import type { DemoUserId } from './api/contracts'
// Persist uncertain requests for retry, scoped by actor, route and exact payload.
// A successful or definitively rejected request ends that intent.
const pending = new Map<string, string>()
const prefix = 'bpe.pendingCommand:'
function uuid(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const a = crypto.getRandomValues(new Uint8Array(16)); a[6] = (a[6] & 15) | 64; a[8] = (a[8] & 63) | 128
  const h = Array.from(a, n => n.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0,8)}-${h.slice(8,12)}-${h.slice(12,16)}-${h.slice(16,20)}-${h.slice(20)}`
}
export async function executeCommand<T>(actor: DemoUserId, route: string, payload: object,
  send: (commandId: string) => Promise<T>): Promise<T> {
  const key = prefix + JSON.stringify([actor, route, payload])
  let id = pending.get(key)
  try { id ??= sessionStorage.getItem(key) ?? undefined } catch { /* memory fallback */ }
  id ??= uuid(); pending.set(key, id)
  try { sessionStorage.setItem(key, id) } catch { /* memory fallback */ }
  function clear() { pending.delete(key); try { sessionStorage.removeItem(key) } catch { /* memory fallback */ } }
  try { const response = await send(id); clear(); return response }
  catch (error) {
    // Unknown delivery (network/5xx/malformed successful response) must reuse ID.
    if (error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 408 && error.status !== 429) clear()
    throw error
  }
}
