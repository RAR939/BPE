import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useApi, useUser } from '../shared/user'
import { executeCommand } from '../shared/commands'
import type { Instance, JsonObject, Task } from '../shared/api/contracts'
import { ErrorNotice } from './common'
import { fieldsFor, PayloadFields, toPayload, type Field, type FieldValues } from './PayloadFields'
export function TasksPage() {
  const api = useApi(), { userId } = useUser()
  const [tasks, setTasks] = useState<Task[]>([]), [loading, setLoading] = useState(true)
  const [error, setError] = useState<unknown>(null), [commandError, setCommandError] = useState<unknown>(null)
  const [busy, setBusy] = useState<string | null>(null), [current, setCurrent] = useState<Instance | null>(null)
  const alive = useRef(false), lock = useRef(false), requestNo = useRef(0)
  useEffect(() => { alive.current = true; return () => { alive.current = false; requestNo.current++ } }, [])
  const refresh = useCallback(async () => {
    const n = ++requestNo.current; setLoading(true)
    try { const list = await api.listTasks(userId); if (alive.current && n === requestNo.current) { setTasks(list); setError(null) } }
    catch (e) { if (alive.current && n === requestNo.current) { setError(e); setTasks([]) } }
    finally { if (alive.current && n === requestNo.current) setLoading(false) }
  }, [api, userId])
  useEffect(() => { void refresh() }, [refresh])
  async function complete(task: Task, result: JsonObject) {
    if (lock.current || task.status !== 'Open' || task.assigneeId !== userId) return
    lock.current = true; setBusy(task.id); setCommandError(null); setCurrent(null)
    const payload = { result }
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
    {loading ? <p role="status">Загрузка задач…</p> : tasks.length === 0 ? <p>Открытых задач нет.</p> : tasks.map(task => <TaskCard
      key={task.id} task={task} busy={busy} onComplete={result => complete(task, result)} />)}
  </section>
}

function TaskCard({ task, busy, onComplete }: {
  task: Task; busy: string | null; onComplete: (result: JsonObject) => Promise<void>
}) {
  const api = useApi()
  const [fields, setFields] = useState<Field[] | null>(null)
  const [values, setValues] = useState<FieldValues>({})
  const [loadError, setLoadError] = useState<unknown>(null)
  const [formError, setFormError] = useState<unknown>(null)
  useEffect(() => {
    let live = true
    setFields(null); setLoadError(null)
    api.getInstance(task.instanceId)
      .then(instance => api.getDefinition(instance.definitionKey, instance.version))
      .then(definition => { if (live) setFields(fieldsFor(definition, 'resultFields', task.nodeId)) })
      .catch(error => { if (live) setLoadError(error) })
    return () => { live = false }
  }, [api, task.instanceId, task.nodeId])

  function submit(event: FormEvent) {
    event.preventDefault()
    if (!fields || busy) return
    setFormError(null)
    try { void onComplete(toPayload(fields, values)) }
    catch (error) { setFormError(error) }
  }

  return <article className="panel">
    <h2>{task.nodeId}</h2><p className="break">Задача: {task.id}</p><p>Статус: {task.status}</p>
    <Link to={`/instances/${encodeURIComponent(task.instanceId)}`}>Открыть экземпляр</Link>
    <ErrorNotice error={loadError}/><ErrorNotice error={formError}/>
    {fields ? <form className="form task-form" onSubmit={submit}>
      <PayloadFields fields={fields} values={values} disabled={!!busy}
        onChange={(field, value) => setValues(old => ({ ...old, [field]: value }))}/>
      <button className="primary" disabled={!!busy || task.status !== 'Open'}>
        {busy === task.id ? 'Отправка…' : 'Завершить задачу'}
      </button>
    </form> : !loadError && <p role="status">Загрузка полей задачи…</p>}
  </article>
}