import { useEffect, useRef, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import type { Definition, DefinitionSummary } from '../shared/api/contracts'
import { useApi, useUser } from '../shared/user'
import { executeCommand } from '../shared/commands'
import { ErrorNotice } from './common'
import { fieldsFor, PayloadFields, toPayload, type FieldValues } from './PayloadFields'
export function StartPage() {
  const api = useApi(), { userId, can } = useUser(), navigate = useNavigate()
  const [definitions, setDefinitions] = useState<DefinitionSummary[]>([])
  const [key, setKey] = useState(''), [version, setVersion] = useState(0)
  const [schema, setSchema] = useState<Definition | null>(null)
  const [values, setValues] = useState<FieldValues>({})
  const [schemaError, setSchemaError] = useState<unknown>(null)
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
  useEffect(() => {
    let live = true
    setSchema(null); setSchemaError(null); setValues({})
    if (key && version > 0) api.getDefinition(key, version)
      .then(definition => { if (live) setSchema(definition) })
      .catch(error => { if (live) setSchemaError(error) })
    return () => { live = false }
  }, [api, key, version, reload])
  const selected = definitions.find(d => d.key === key)
  const currentSchema = schema?.key === key && schema.version === version ? schema : null
  const fields = currentSchema ? fieldsFor(currentSchema, 'inputFields') : []
  async function start(e: FormEvent) {
    e.preventDefault(); if (lock.current || !can('start-process') || !currentSchema) return
    lock.current = true; setBusy(true); setError(null)

    try {
      const payload = { definitionKey: key, version, input: toPayload(fields, values) }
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
        <ErrorNotice error={schemaError}/>
        {currentSchema ? <PayloadFields fields={fields} values={values} disabled={busy}
          onChange={(field, value) => setValues(old => ({ ...old, [field]: value }))} />
          : !schemaError && <p role="status">Загрузка полей процесса…</p>}
        {!can('start-process') && <p>У текущего пользователя нет права запуска процессов.</p>}
        <button className="primary" disabled={busy || !can('start-process') || !currentSchema}>{busy ? 'Запуск…' : 'Запустить'}</button>
      </form>}</>}
  </section>
}
