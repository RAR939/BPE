import { useCallback, useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useApi, useUser } from '../shared/user'
import { executeCommand } from '../shared/commands'
import type { Instance, Task } from '../shared/api/contracts'
import { ErrorNotice } from './common'
export function TasksPage() {
  const api = useApi(), { userId } = useUser()
  const [tasks, setTasks] = useState<Task[]>([]), [loading, setLoading] = useState(true)
  const [error, setError] = useState<unknown>(null), [commandError, setCommandError] = useState<unknown>(null)
  const [busy, setBusy] = useState<string | null>(null), [current, setCurrent] = useState<Instance | null>(null)
  const [choices, setChoices] = useState<Record<string, boolean>>({})
  const alive = useRef(false), lock = useRef(false), requestNo = useRef(0)
  useEffect(() => { alive.current = true; return () => { alive.current = false; requestNo.current++ } }, [])
  const refresh = useCallback(async () => {
    const n = ++requestNo.current; setLoading(true)
    try { const list = await api.listTasks(userId); if (alive.current && n === requestNo.current) { setTasks(list); setError(null) } }
    catch (e) { if (alive.current && n === requestNo.current) { setError(e); setTasks([]) } }
    finally { if (alive.current && n === requestNo.current) setLoading(false) }
  }, [api, userId])
  useEffect(() => { void refresh() }, [refresh])
  async function complete(task: Task) {
    if (lock.current || task.status !== 'Open' || task.assigneeId !== userId) return
    lock.current = true; setBusy(task.id); setCommandError(null); setCurrent(null)
    const payload = { result: { approved: choices[task.id] ?? true } }
    try { await executeCommand(userId, `/api/tasks/${encodeURIComponent(task.id)}/complete`, payload, commandId => api.completeTask(task.id, { commandId, ...payload })) }
    catch (e) { if (alive.current) setCommandError(e) }
    finally {
      if (alive.current) {
        await refresh()
        try { const instance = await api.getInstance(task.instanceId); if (alive.current) setCurrent(instance) }
        catch (e) { if (alive.current) setError(e) }
        if (alive.current) setBusy(null)
      }
      lock.current = false
    }
  }
  return <section><h1>Мои задачи</h1><p>Исполнитель: {userId}</p><button disabled={!!busy || loading} onClick={() => void refresh()}>Обновить задачи</button>
    <ErrorNotice error={error}/><ErrorNotice error={commandError}/>{current && <div className="panel" role="status">Актуальный экземпляр: <strong>{current.status}</strong>{current.outcome ? ` — ${current.outcome}` : ''}. <Link to={`/instances/${encodeURIComponent(current.id)}`}>Открыть экземпляр</Link></div>}
    {loading ? <p role="status">Загрузка задач…</p> : tasks.length === 0 ? <p>Открытых задач нет.</p> : tasks.map(t => <article className="panel" key={t.id}><h2>{t.nodeId}</h2><p className="break">Задача: {t.id}</p><p>Статус: {t.status}</p><Link to={`/instances/${encodeURIComponent(t.instanceId)}`}>Открыть экземпляр</Link>
      <div className="toolbar"><label>Решение <select disabled={!!busy} value={String(choices[t.id] ?? true)} onChange={e => setChoices(old => ({ ...old, [t.id]: e.target.value === 'true' }))}><option value="true">Согласовать</option><option value="false">Отклонить</option></select></label><button className="primary" disabled={!!busy || t.status !== 'Open' || t.assigneeId !== userId} onClick={() => void complete(t)}>{busy === t.id ? 'Отправка…' : 'Завершить задачу'}</button></div></article>)}
  </section>
}
