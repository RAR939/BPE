import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { createApiClient } from './api/client'
import type { DemoUser, ProcessPermission, ProcessRole } from './api/contracts'

export const USER_KEY = 'bpe.userId'
export const PERMISSION_LABELS: Record<ProcessPermission, string> = {
  'start-process': 'Запускать процессы',
  'publish-process': 'Публиковать схемы',
  'manage-instances': 'Управлять всеми экземплярами',
  'manage-users': 'Создавать пользователей и роли',
}
const builtIn: DemoUser[] = [
  { id: 'student', name: 'Студент', role: 'initiator' },
  { id: 'secretary', name: 'Секретарь', role: 'executor' },
  { id: 'supervisor', name: 'Руководитель', role: 'administrator' },
]
const defaults: ProcessRole[] = [
  { id: 'initiator', name: 'Инициатор', permissions: ['start-process'] },
  { id: 'executor', name: 'Исполнитель', permissions: [] },
  { id: 'administrator', name: 'Администратор', permissions: Object.keys(PERMISSION_LABELS) as ProcessPermission[] },
]

export function readUserId(): string {
  try { return localStorage.getItem(USER_KEY) || 'student' } catch { return 'student' }
}

const UserContext = createContext<{
  userId: string; can: (permission: ProcessPermission) => boolean;
  setUserId: (id: string) => void; users: DemoUser[]; roles: ProcessRole[];
  addUser: (user: DemoUser) => Promise<void>; changeUserRole: (id: string, role: string) => Promise<void>; deleteUser: (id: string) => Promise<void>; addRole: (role: ProcessRole) => Promise<void>; deleteRole: (id: string) => Promise<void>;
} | null>(null)

export function UserProvider({ children }: { children: ReactNode }) {
  const [userId, set] = useState(readUserId)
  const [users, setUsers] = useState(builtIn)
  const [roles, setRoles] = useState(defaults)
  const directory = useMemo(() => createApiClient(() => 'student'), [])
  const api = useMemo(() => createApiClient(() => userId), [userId])

  useEffect(() => {
    let active = true
    directory.listUsers().then(list => {
      if (!active) return
      setUsers(list)
      set(id => list.some(user => user.id === id) ? id : 'student')
    }).catch(() => { /* Keep demo options while the directory is unavailable. */ })
    directory.listRoles().then(list => {
      if (active) setRoles(list)
    }).catch(() => { /* Keep built-in permissions while the directory is unavailable. */ })
    return () => { active = false }
  }, [directory])

  function setUserId(id: string) {
    try { localStorage.setItem(USER_KEY, id) } catch { /* in-memory fallback */ }
    set(id)
  }

  async function addUser(user: DemoUser) {
    const saved = await api.createUser(user)
    setUsers(list => [...list, saved])
  }

  async function deleteUser(id: string) {
    await api.deleteUser(id)
    setUsers(list => list.filter(user => user.id !== id))
  }

  async function changeUserRole(id: string, role: string) {
    const saved = await api.changeUserRole(id, role)
    setUsers(list => list.map(user => user.id === id ? saved : user))
  }

  async function addRole(role: ProcessRole) {
    const saved = await api.createRole(role)
    setRoles(list => [...list, saved])
  }

  async function deleteRole(id: string) {
    await api.deleteRole(id)
    setRoles(list => list.filter(role => role.id !== id))
  }

  const permissions = roles.find(role => role.id === users.find(user => user.id === userId)?.role)?.permissions
  const can = (permission: ProcessPermission) => permissions?.includes(permission) ?? false
  return <UserContext.Provider value={{ userId, setUserId, users, roles, addUser, changeUserRole, deleteUser, addRole, deleteRole, can }}>
    {children}
  </UserContext.Provider>
}

export function useUser() {
  const value = useContext(UserContext)
  if (!value) throw new Error('UserProvider отсутствует')
  return value
}
export function useApi() { const { userId } = useUser(); return useMemo(() => createApiClient(() => userId), [userId]) }
