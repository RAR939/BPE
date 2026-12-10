import { useState, type FormEvent } from 'react'
import { PERMISSION_LABELS, useUser } from '../shared/user'
import type { DemoUser, ProcessPermission } from '../shared/api/contracts'
import { ErrorNotice } from './common'

const identifierPattern = '[a-z][a-z0-9_\\-]{0,62}'

export function UsersPage() {
  const { users, roles, can, addUser, deleteRole } = useUser()
  const [id, setId] = useState('')
  const [name, setName] = useState('')
  const [deleting, setDeleting] = useState<string | null>(null)
  const [roleError, setRoleError] = useState<unknown>(null)
  const [newRole, setNewRole] = useState('executor')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError(null)
    try {
      await addUser({ id: id.trim(), name: name.trim(), role: newRole })
      setId('')
      setName('')
    } catch (failure) { setError(failure) }
    finally { setBusy(false) }
  }

  async function removeRole(id: string, label: string) {
    if (deleting || !window.confirm(`Удалить роль «${label}»?`)) return
    setDeleting(id)
    setRoleError(null)
    try {
      await deleteRole(id)
      if (newRole === id) setNewRole('executor')
    } catch (failure) { setRoleError(failure) }
    finally { setDeleting(null) }
  }

  return <section className="users-page">
    <h1>Пользователи и роли</h1>
    <div className="users-grid">
      <section className="panel directory-card">
        <h2>Пользователи</h2>
        <ul className="directory-list">{users.map(user => <li key={user.id}>
          <div><strong>{user.name}</strong><code>{user.id}</code></div>
          <UserRoleControl key={user.role} user={user} />
        </li>)}</ul>
      </section>
      <section className="panel directory-card">
        <h2>Роли</h2>
        <ErrorNotice error={roleError}/>
        <ul className="directory-list role-list">{roles.map(role => <li key={role.id}>
          <div><strong>{role.name}</strong><code>{role.id}</code></div>
          {can('manage-users') && role.permissions.every(can) &&
            !['initiator', 'executor', 'administrator'].includes(role.id) && (
              users.some(user => user.role === role.id) ? <span className="role-tag">Назначена</span> :
              <button type="button" className="danger" disabled={!!deleting}
                aria-label={`Удалить роль ${role.name}`} onClick={() => void removeRole(role.id, role.name)}>
                {deleting === role.id ? 'Удаляем…' : 'Удалить'}
              </button>
          )}
          <p>{role.permissions.map(permission => PERMISSION_LABELS[permission]).join(' · ') || 'Только назначенные задачи'}</p>
        </li>)}</ul>
      </section>
    </div>
    {can('manage-users') ? <div className="users-grid">
      <form className="panel form" onSubmit={submit}>
        <h2>Добавить пользователя</h2>
        <label>ID пользователя<input required pattern={identifierPattern} value={id} onChange={event => setId(event.target.value)} /></label>
        <label>Имя<input required maxLength={100} value={name} onChange={event => setName(event.target.value)} /></label>
        <label>Роль<select aria-label="Роль" value={newRole} onChange={event => setNewRole(event.target.value)}>
          {roles.filter(role => role.permissions.every(can)).map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
        </select></label>
        <ErrorNotice error={error}/>
        <button className="primary" disabled={busy}>{busy ? 'Добавляем…' : 'Добавить пользователя'}</button>
      </form>
      <RoleForm />
    </div> : <p>Для добавления пользователей и ролей требуется соответствующее право.</p>}
  </section>
}

function UserRoleControl({ user }: { user: DemoUser }) {
  const { roles, can, changeUserRole, deleteUser, userId } = useUser()
  const [selected, setSelected] = useState(user.role)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const current = roles.find(role => role.id === user.role)
  const editable = can('manage-users') && current?.permissions.every(can)
    && !['student', 'secretary', 'supervisor'].includes(user.id)

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (!editable || busy || selected === user.role) return
    setBusy(true); setError(null)
    try { await changeUserRole(user.id, selected) }
    catch (failure) { setError(failure) }
    finally { setBusy(false) }
  }

  async function remove() {
    if (busy || user.id === userId || !window.confirm(`Удалить пользователя «${user.name}»?`)) return
    setBusy(true); setError(null)
    try { await deleteUser(user.id) }
    catch (failure) { setError(failure) }
    finally { setBusy(false) }
  }

  if (!editable) return <span className="role-tag">{current?.name ?? user.role}</span>
  return <form className="user-role-control" onSubmit={submit}>
    <select aria-label={`Роль пользователя ${user.name} (${user.id})`} value={selected}
      disabled={busy} onChange={event => setSelected(event.target.value)}>
      {roles.filter(role => role.permissions.every(can)).map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
    </select>
    {selected !== user.role && <button className="primary" disabled={busy}>Сохранить роль</button>}
    {user.id !== userId && <button type="button" className="danger" disabled={busy}
      aria-label={`Удалить пользователя ${user.name} (${user.id})`} onClick={() => void remove()}>Удалить</button>}
    <ErrorNotice error={error}/>
  </form>
}

function RoleForm() {
  const { can, addRole } = useUser()
  const [id, setId] = useState('')
  const [name, setName] = useState('')
  const [permissions, setPermissions] = useState<ProcessPermission[]>([])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const available = (Object.keys(PERMISSION_LABELS) as ProcessPermission[]).filter(can)

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setError(null)
    try {
      await addRole({ id: id.trim(), name: name.trim(), permissions })
      setId('')
      setName('')
      setPermissions([])
    } catch (failure) { setError(failure) }
    finally { setBusy(false) }
  }

  return <form className="panel form" onSubmit={submit}>
    <h2>Добавить роль</h2>
    <label>ID роли<input required pattern={identifierPattern} value={id} onChange={event => setId(event.target.value)} /></label>
    <label>Название роли<input required maxLength={100} value={name} onChange={event => setName(event.target.value)} /></label>
    <fieldset className="role-permissions"><legend>Права роли</legend>{available.map(permission => <label key={permission}>
      <input type="checkbox" checked={permissions.includes(permission)} onChange={event => setPermissions(
        current => event.target.checked ? [...current, permission] : current.filter(item => item !== permission)
      )} />
      {PERMISSION_LABELS[permission]}
    </label>)}</fieldset>
    <ErrorNotice error={error}/>
    <button className="primary" disabled={busy}>{busy ? 'Добавляем…' : 'Добавить роль'}</button>
  </form>
}
