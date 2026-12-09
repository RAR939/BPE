import { useEffect, useRef, useState } from 'react'
import Viewer from 'bpmn-js/lib/Viewer'
import 'bpmn-js/dist/assets/diagram-js.css'
import 'bpmn-js/dist/assets/bpmn-js.css'
import 'bpmn-js/dist/assets/bpmn-font/css/bpmn.css'

type Canvas = { zoom: (mode: 'fit-viewport') => void; addMarker: (id: string, marker: string) => void; removeMarker: (id: string, marker: string) => void }
type Registry = { get: (id: string) => unknown }
export function BpmnViewer({ xml, activeNodeIds }: { xml: string; activeNodeIds: string[] }) {
  const host = useRef<HTMLDivElement>(null), viewer = useRef<Viewer | null>(null)
  const markers = useRef<string[]>([])
  const [readyXml, setReadyXml] = useState<string | null>(null), [error, setError] = useState(''), [missing, setMissing] = useState<string[]>([])
  useEffect(() => {
    if (!host.current) return
    let live = true; setReadyXml(null); setError(''); setMissing([]); markers.current = []
    // Separate container for each asynchronous import, so an obsolete import cannot paint a newer diagram.
    const container = document.createElement('div'); container.style.height = '100%'; host.current.appendChild(container)
    const v = new Viewer({ container }); viewer.current = v
    v.importXML(xml).then(() => { if (live) { (v.get('canvas') as Canvas).zoom('fit-viewport'); setReadyXml(xml) } })
      .catch(e => { if (live) setError(e instanceof Error ? e.message : String(e)) })
    return () => { live = false; viewer.current = null; v.destroy(); container.remove() }
  }, [xml])
  useEffect(() => {
    if (readyXml !== xml || !viewer.current) return
    const canvas = viewer.current.get('canvas') as Canvas, registry = viewer.current.get('elementRegistry') as Registry
    for (const id of markers.current) canvas.removeMarker(id, 'bpe-active')
    const next = [...new Set(activeNodeIds)]; markers.current = next.filter(id => registry.get(id))
    markers.current.forEach(id => canvas.addMarker(id, 'bpe-active'))
    setMissing(next.filter(id => !registry.get(id)))
  }, [readyXml, xml, activeNodeIds])
  return <div><div className="diagram" aria-label="BPMN-схема экземпляра" ref={host}/>
    {readyXml !== xml && !error && <p role="status">Загрузка схемы…</p>}{error && <p role="alert">Ошибка BPMN: {error}</p>}
    {missing.length > 0 && <p role="alert">Узлы отсутствуют в XML: {missing.join(', ')}</p>}
    <p>Активные узлы: {activeNodeIds.length ? activeNodeIds.join(', ') : 'нет'}</p></div>
}
