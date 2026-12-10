import { useCallback, useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useApi, useUser } from '../shared/user'
import { executeCommand } from '../shared/commands'
import { ApiError } from '../shared/api/client'
import type { Definition, DemoUser, HistoryItem, Instance } from '../shared/api/contracts'
import { BpmnViewer } from './BpmnViewer'
import { ErrorNotice, isTerminal, statusLabel } from './common'
type Action = 'pause' | 'resume' | 'cancel'
const actionLabels: Record<Action, string> = { pause: 'Пауза', resume: 'Возобновить', cancel: 'Отменить' }
export function InstancePage() {
  const { id } = useParams<{ id: string }>()
  return id ? <InstanceDetails key={id} id={id}/> : <p>Не указан ID экземпляра.</p>
}
function InstanceDetails({ id }: { id: string }) {
  const api = useApi(), { userId, can, users } = useUser()
  const [instance, setInstance] = useState<Instance | null>(null), [history, setHistory] = useState<HistoryItem[]>([])
  const [definition, setDefinition] = useState<Definition | null>(null)
  const [readError, setReadError] = useState<unknown>(null), [commandError, setCommandError] = useState<unknown>(null)
  const [diagramError, setDiagramError] = useState<unknown>(null), [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false), [refreshDiagram, setRefreshDiagram] = useState(0)
  const alive = useRef(false), lock = useRef(false), requestNo = useRef(0)
  useEffect(() => { alive.current = true; return () => { alive.current = false; requestNo.current++ } }, [])
  const refresh = useCallback(async () => {
    const n = ++requestNo.current
    try {
      const current = await api.getInstance(id)
      const entries = await api.getHistory(id)
      if (!alive.current || n !== requestNo.current) return
      setInstance(current); setHistory(entries); setReadError(null)
    } catch (e) {
      if (alive.current && n === requestNo.current) {
        setReadError(e)
        if (e instanceof ApiError && [401, 403, 404].includes(e.status)) { setInstance(null); setHistory([]) }
      }
    } finally { if (alive.current && n === requestNo.current) setLoading(false) }
  }, [api, id])
  useEffect(() => { void refresh() }, [refresh])
  const terminal = instance ? isTerminal(instance.status) : false
  useEffect(() => {
    if (terminal || busy) return
    let stopped = false; let timer: ReturnType<typeof setTimeout>
    const tick = async () => { if (!stopped) { await refresh(); if (!stopped) timer = setTimeout(tick, 1500) } }
    timer = setTimeout(tick, 1500)
    return () => { stopped = true; clearTimeout(timer) }
  }, [refresh, terminal, busy])
  const key = instance?.definitionKey, version = instance?.version
  useEffect(() => {
    let live = true; setDefinition(null); setDiagramError(null)
    if (key !== undefined && version !== undefined) api.getDefinition(key, version)
      .then(d => { if (live) setDefinition(d) }).catch(e => { if (live) setDiagramError(e) })
    return () => { live = false }
  }, [api, key, version, refreshDiagram])
  async function command(action: Action) {
    if (lock.current || !instance || readError || terminal || (userId !== instance.createdBy && !can('manage-instances'))) return
    if ((action === 'pause' && instance.status !== 'Running') || (action === 'resume' && instance.status !== 'Paused')) return
    lock.current = true; requestNo.current++; setBusy(true); setCommandError(null)
    const send = { pause: api.pauseInstance, resume: api.resumeInstance, cancel: api.cancelInstance }[action]
    try { await executeCommand(userId, `/api/instances/${encodeURIComponent(id)}/${action}`, {}, commandId => send(id, { commandId })) }
    catch (e) { if (alive.current) setCommandError(e) }
    finally { if (alive.current) { await refresh(); if (alive.current) setBusy(false) } lock.current = false }
  }
  const canManage = instance && (instance.createdBy === userId || can('manage-instances')) && !terminal
  return <section><h1>Экземпляр процесса</h1><p className="break">ID: {id}</p><Link to="/tasks">Перейти к задачам</Link>
    <div className="toolbar"><button disabled={busy || loading} onClick={() => { void refresh(); if (diagramError) setRefreshDiagram(n => n + 1) }}>Обновить</button></div>
    <ErrorNotice error={readError}/><ErrorNotice error={commandError}/>
    {loading && <p role="status">Загрузка экземпляра…</p>}
    {instance && <><div className="panel"><h2>{definition?.name ?? instance.definitionKey}</h2>
      <dl className="facts"><dt>Статус</dt><dd data-testid="instance-status"><strong>{instance.status}</strong> — {statusLabel[instance.status]}</dd><dt>Закреплённая версия</dt><dd>{instance.version}</dd><dt>Ревизия</dt><dd>{instance.revision}</dd><dt>Автор</dt><dd>{instance.createdBy}</dd><dt>Итог</dt><dd>{instance.outcome ?? '—'}</dd></dl>
      {canManage && <div className="toolbar">{(['pause','resume','cancel'] as const).map(action => <button key={action} disabled={busy || !!readError || (action === 'pause' && instance.status !== 'Running') || (action === 'resume' && instance.status !== 'Paused')} onClick={() => void command(action)}>{actionLabels[action]}</button>)}</div>}
      {busy && <p role="status">Выполнение команды…</p>}
    </div><div className="panel"><h2>Схема исполнения</h2><ErrorNotice error={diagramError}/>{definition && definition.key === key && definition.version === version ? <BpmnViewer xml={definition.bpmnXml} activeNodeIds={instance.activeNodeIds}/> : !diagramError && <p>Загрузка закреплённой версии…</p>}</div>
    <div className="data-grid"><div className="panel"><h2>Заявка</h2><pre>{JSON.stringify(instance.input, null, 2)}</pre></div><div className="panel"><h2>Результаты</h2><pre>{JSON.stringify(instance.results, null, 2)}</pre></div></div>
    <div className="panel"><h2>История переходов</h2><DecisionHistory history={history} instance={instance} users={users}/>{!history.length ? <p>Записей пока нет.</p> : <div className="table-scroll"><table><thead><tr>{['№','Событие','Время (UTC)','Участник','Статус','Узел','Откуда','Куда','Задача'].map(t => <th key={t}>{t}</th>)}</tr></thead><tbody>{history.map(h => <tr key={h.sequence}><td>{h.sequence}</td><td>{h.kind}</td><td>{h.at}</td><td>{h.actorId}</td><td>{h.status}</td><td>{h.nodeId ?? '—'}</td><td>{h.fromNodeId ?? '—'}</td><td>{h.toNodeId ?? '—'}</td><td>{h.taskId ?? '—'}</td></tr>)}</tbody></table></div>}</div></>}
  </section>
}

const decisionTime = new Intl.DateTimeFormat('ru-RU', {
  timeZone: 'UTC', dateStyle: 'medium', timeStyle: 'medium',
})

function DecisionHistory({ history, instance, users }: {
  history: HistoryItem[]; instance: Instance; users: DemoUser[]
}) {
  const decisions = history.flatMap(entry => {
    if (entry.kind !== 'TaskCompleted' || !entry.nodeId) return []
    const result = instance.results[entry.nodeId]
    if (!result || typeof result !== 'object' || Array.isArray(result)) return []
    const decision = typeof result.approved === 'boolean' ? result.approved : result.authorized
    if (typeof decision !== 'boolean') return []
    const person = users.find(user => user.id === entry.actorId)
    return [{ entry, decision, actor: person ? `${person.name} (${person.id})` : entry.actorId,
      reason: typeof result.reason === 'string' ? result.reason.trim() : '' }]
  })
  if (!decisions.length) return null

  return <section className="decision-history" aria-labelledby="decision-history-title">
    <h3 id="decision-history-title">Решения по заявке</h3>
    <ul className="decision-list">{decisions.map(({ entry, decision, actor, reason }) => <li key={entry.sequence}>
      <div className="decision-line">
        <strong className={decision ? 'decision-approved' : 'decision-rejected'}>{decision ? 'Согласовано' : 'Отклонено'}</strong>
        <span className="break">{actor}</span>
        <time dateTime={entry.at}>{decisionTime.format(new Date(entry.at))} UTC</time>
      </div>
      <p className="decision-node break">Шаг: {entry.nodeId}</p>
      {reason && <p className="decision-reason"><strong>Причина:</strong> {reason}</p>}
    </li>)}</ul>
  </section>
}