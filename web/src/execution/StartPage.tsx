import { useEffect, useRef, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import type { DefinitionSummary } from '../shared/api/contracts'
import { useApi, useUser } from '../shared/user'
import { executeCommand } from '../shared/commands'
import { ErrorNotice } from './common'
export function StartPage() {
  const api = useApi(), { userId } = useUser(), navigate = useNavigate()
  const [definitions, setDefinitions] = useState<DefinitionSummary[]>([])
  const [key, setKey] = useState(''), [version, setVersion] = useState(0)
  const [title, setTitle] = useState(''), [description, setDescription] = useState('')
  const [loading, setLoading] = useState(true), [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null), [reload, setReload] = useState(0)
  const alive = useRef(false), lock = useRef(false)
  useEffect(() => { alive.current = true; return () => { alive.current = false } }, [])
  useEffect(() => {
    let live = true; setLoading(true); setError(null)
    api.listDefinitions().then(list => {
      if (!live) return; setDefinitions(list); setKey(list[0]?.key ?? ''); setVersion(list[0]?.latestVersion ?? 0)
    }).catch(e => { if (live) setError(e) }).finally(() => { if (live) setLoading(false) })
    return () => { live = false }
  }, [api, reload])
  const selected = definitions.find(d => d.key === key)
  async function start(e: FormEvent) {
    e.preventDefault(); if (lock.current || userId !== 'student' || !selected || version < 1) return
    lock.current = true; setBusy(true); setError(null)
    const payload = { definitionKey: key, version, input: { title, description } }
    try {
      const instance = await executeCommand(userId, '/api/instances', payload, commandId => api.startInstance({ commandId, ...payload }))
      if (alive.current) navigate(`/instances/${encodeURIComponent(instance.id)}`)
    } catch (e) { if (alive.current) setError(e) }
    finally { lock.current = false; if (alive.current) setBusy(false) }
  }
  return <section><h1>Запуск процесса</h1><p>Выберите опубликованную версию и заполните заявку.</p>
    <ErrorNotice error={error}/>{loading ? <p role="status">Загрузка определений…</p> : <>
      <button onClick={() => setReload(n => n + 1)} disabled={busy}>Обновить список</button>
      {!definitions.length ? <p>Нет доступных определений. Опубликуйте процесс в редакторе.</p> :
      <form className="panel form" onSubmit={start}>
        <label>Определение<select value={key} disabled={busy} onChange={e => { const d = definitions.find(d => d.key === e.target.value); setKey(e.target.value); setVersion(d?.latestVersion ?? 0) }}>{definitions.map(d => <option key={d.key} value={d.key}>{d.name} ({d.key})</option>)}</select></label>
        <label>Версия<select value={version} disabled={busy} onChange={e => setVersion(Number(e.target.value))}>{Array.from({ length: selected?.latestVersion ?? 0 }, (_, i) => i + 1).map(v => <option key={v} value={v}>{v}</option>)}</select></label>
        <label>Название заявки<input value={title} disabled={busy} onChange={e => setTitle(e.target.value)} /></label>
        <label>Описание<textarea value={description} disabled={busy} onChange={e => setDescription(e.target.value)} /></label>
        {userId !== 'student' && <p>Запуск доступен только студенту.</p>}
        <button className="primary" disabled={busy || userId !== 'student' || !version}>{busy ? 'Запуск…' : 'Запустить'}</button>
      </form>}</>}
  </section>
}
