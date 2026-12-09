import { createContext, useContext, useMemo, useState, type ReactNode } from 'react'
import { createApiClient } from './api/client'
import type { DemoUserId } from './api/contracts'
export const USER_KEY = 'bpe.userId'
export const USERS: Record<DemoUserId, string> = { student: 'Студент', secretary: 'Секретарь', supervisor: 'Руководитель' }
export function readUserId(): DemoUserId {
  try { const id = localStorage.getItem(USER_KEY); if (id === 'secretary' || id === 'supervisor' || id === 'student') return id } catch { /* default */ }
  return 'student'
}
const UserContext = createContext<{ userId: DemoUserId; setUserId: (id: DemoUserId) => void } | null>(null)
export function UserProvider({ children }: { children: ReactNode }) {
  const [userId, set] = useState(readUserId)
  function setUserId(id: DemoUserId) { try { localStorage.setItem(USER_KEY, id) } catch { /* in-memory fallback */ } set(id) }
  return <UserContext.Provider value={{ userId, setUserId }}>{children}</UserContext.Provider>
}
export function useUser() { const value = useContext(UserContext); if (!value) throw new Error('UserProvider отсутствует'); return value }
export function useApi() { const { userId } = useUser(); return useMemo(() => createApiClient(() => userId), [userId]) }
