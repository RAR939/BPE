import React, { useCallback, useEffect, useRef, useState } from 'react';
import { BpmnModeler, BpmnModelerHandle } from './BpmnModeler';
import { NodeProperties } from './NodeProperties';
import { useApi } from '../shared/user';
import type {
  DefinitionSummary,
  Definition,
  PublishRequest,
  ApiProblem,
} from '../shared/api/contracts';

const EMPTY_BPMN_XML = `<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" id="Definitions_1" targetNamespace="http://bpmn.io/schema/bpmn" exporter="bpmn-js" exporterVersion="17.0.0">
  <bpmn:process id="Process_1" isExecutable="true">
    <bpmn:startEvent id="Start"><bpmn:outgoing>Finish</bpmn:outgoing></bpmn:startEvent>
    <bpmn:endEvent id="End"><bpmn:incoming>Finish</bpmn:incoming></bpmn:endEvent>
    <bpmn:sequenceFlow id="Finish" sourceRef="Start" targetRef="End" />
  </bpmn:process>
  <bpmndi:BPMNDiagram id="BPMNDiagram_1">
    <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
      <bpmndi:BPMNShape id="Start_di" bpmnElement="Start"><dc:Bounds x="140" y="130" width="36" height="36" /></bpmndi:BPMNShape>
      <bpmndi:BPMNShape id="End_di" bpmnElement="End"><dc:Bounds x="320" y="130" width="36" height="36" /></bpmndi:BPMNShape>
      <bpmndi:BPMNEdge id="Finish_di" bpmnElement="Finish"><di:waypoint x="176" y="148" /><di:waypoint x="320" y="148" /></bpmndi:BPMNEdge>
    </bpmndi:BPMNPlane>
  </bpmndi:BPMNDiagram>
</bpmn:definitions>`;

function uuidv4(): string {
  if (typeof crypto !== 'undefined' && crypto.randomUUID) {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export const EditorPage: React.FC = () => {
  const api = useApi();
  const modelerRef = useRef<BpmnModelerHandle>(null);

  const [definitions, setDefinitions] = useState<DefinitionSummary[]>([]);
  const [selectedKey, setSelectedKey] = useState<string>('');
  const [draftKey, setDraftKey] = useState('');
  const [draftName, setDraftName] = useState('');
  const [versions, setVersions] = useState<number[]>([]);
  const [selectedVersion, setSelectedVersion] = useState<number | null>(null);

  const [xml, setXml] = useState<string>(EMPTY_BPMN_XML);
  const [nodeSettings, setNodeSettings] = useState<Record<string, any>>({});
  const [transitionSettings, setTransitionSettings] = useState<Record<string, any>>({});

  const [showProperties, setShowProperties] = useState(false);
  const [selectedElement, setSelectedElement] = useState<any | null>(null);

  const [publishing, setPublishing] = useState(false);
  const [archiving, setArchiving] = useState(false);
  const [publishError, setPublishError] = useState<ApiProblem | null>(null);
  const [highlightElementId, setHighlightElementId] = useState<string | null>(null);
  const [successMessage, setSuccessMessage] = useState<string | null>(null);

  useEffect(() => {
    api.listDefinitions().then((list: any) => {
      setDefinitions(list);
      if (list.length > 0 && !selectedKey) {
        setSelectedKey(list[0].key);
      }
    }).catch(() => {/* ignore */});
  }, [api]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (!selectedKey) return;
    const summary = definitions.find((d: any) => d.key === selectedKey);
    if (!summary) return;

    const vs = Array.from({ length: summary.latestVersion }, (_, i) => i + 1);
    setVersions(vs);
    setSelectedVersion(summary.latestVersion);
    setPublishError(null);
    setSuccessMessage(null);
  }, [selectedKey, definitions]);

  useEffect(() => {
    if (!selectedKey || selectedVersion == null) return;

    let cancelled = false;
    api.getDefinition(selectedKey, selectedVersion)
      .then((def: any) => {
        if (cancelled) return;
        setXml(def.bpmnXml || EMPTY_BPMN_XML);
        setNodeSettings(def.nodeSettings ?? {});
        setTransitionSettings(def.transitionSettings ?? {});
        setSelectedElement(null);
        setHighlightElementId(null);
        setPublishError(null);
        setSuccessMessage(null);
      })
      .catch(() => { if (!cancelled) setXml(EMPTY_BPMN_XML); });

    return () => { cancelled = true; };
  }, [api, selectedKey, selectedVersion]);

  const handleNodeSettingsChange = useCallback((nodeId: string, settings: Record<string, any>) => {
    setNodeSettings((prev) => {
      const next = { ...prev };
      const cleaned = Object.fromEntries(
        Object.entries(settings).filter(([, v]) => v !== undefined && v !== '')
      );
      if (Object.keys(cleaned).length === 0) {
        delete next[nodeId];
      } else {
        next[nodeId] = cleaned;
      }
      return next;
    });
  }, []);

  const handleTransitionSettingsChange = useCallback((flowId: string, settings: Record<string, any>) => {
    setTransitionSettings((prev) => {
      const next = { ...prev };
      if (!settings.condition) {
        delete next[flowId];
      } else {
        next[flowId] = settings;
      }
      return next;
    });
  }, []);

  const handleDefaultFlowChange = useCallback((gatewayId: string, flowId: string) => {
    modelerRef.current?.setDefaultFlow(gatewayId, flowId);
  }, []);

  function newProcess() {
    setSelectedKey('');
    setSelectedVersion(null);
    setVersions([]);
    setDraftKey('');
    setDraftName('');
    setXml(EMPTY_BPMN_XML);
    setNodeSettings({});
    setTransitionSettings({});
    setSelectedElement(null);
    setHighlightElementId(null);
    setPublishError(null);
    setSuccessMessage(null);
  }

  async function archiveProcess() {
    if (!selectedKey || publishing || archiving ||
        !window.confirm(`Удалить сценарий «${selectedKey}» из списка? Уже запущенные экземпляры продолжат работу.`)) return;
    setArchiving(true);
    setPublishError(null);
    try {
      await api.deleteDefinition(selectedKey);
      setDefinitions(current => current.filter(item => item.key !== selectedKey));
      newProcess();
      setSuccessMessage('Сценарий удалён из списка');
    } catch (error: any) {
      setPublishError(error.problem ?? { type: 'about:blank', title: 'Не удалось удалить сценарий',
        status: 0, detail: error.message, code: 'archive_error' });
    } finally { setArchiving(false); }
  }

  const creating = !selectedKey;
  const validDraft = /^[a-z][a-z0-9_-]{0,62}$/.test(draftKey.trim()) && draftName.trim() !== '';
  const handlePublish = async () => {
    if (!modelerRef.current || (creating && !validDraft)) return;
    setPublishing(true);
    setPublishError(null);
    setSuccessMessage(null);
    setHighlightElementId(null);

    try {
      let currentXml = await modelerRef.current.exportXml();
      if (creating) {
        const document = new DOMParser().parseFromString(currentXml, 'application/xml');
        const process = document.getElementsByTagNameNS('http://www.omg.org/spec/BPMN/20100524/MODEL', 'process')[0];
        if (!process) throw new Error('В схеме отсутствует процесс.');
        process.setAttribute('name', draftName.trim());
        currentXml = new XMLSerializer().serializeToString(document);
      }
      const existingElementIds = new Set<string>();
      const modeler = modelerRef.current.getModeler();
      if (modeler) {
        const registry = modeler.get('elementRegistry');
        registry.getAll().forEach((el: any) => existingElementIds.add(el.id));
      }

      const cleanedNodeSettings: Record<string, any> = {};
      for (const [id, settings] of Object.entries(nodeSettings)) {
        if (existingElementIds.has(id)) cleanedNodeSettings[id] = settings;
      }

      const cleanedTransitionSettings: Record<string, any> = {};
      for (const [id, settings] of Object.entries(transitionSettings)) {
        if (existingElementIds.has(id)) cleanedTransitionSettings[id] = settings;
      }

      const request: PublishRequest = {
        commandId: uuidv4(),
        ...(creating ? { createOnly: true } : {}),
        bpmnXml: currentXml,
        nodeSettings: cleanedNodeSettings,
        transitionSettings: cleanedTransitionSettings,
      };

      const key = selectedKey || draftKey.trim();
      const published = await api.publishDefinition(key, request);

      setSuccessMessage(`Опубликована версия ${published.version}`);
      setXml(published.bpmnXml);
      setNodeSettings(published.nodeSettings ?? {});
      setTransitionSettings(published.transitionSettings ?? {});

      const list = await api.listDefinitions();
      setDefinitions(list);
      setSelectedKey(published.key);
      setSelectedVersion(published.version);
    } catch (err: any) {
      const problem: ApiProblem = err.problem ?? {
        type: 'about:blank',
        title: 'Ошибка публикации',
        status: err.status ?? 0,
        detail: err.message ?? 'Неизвестная ошибка',
        code: 'unknown',
      };
      setPublishError(problem);
      if (problem.errors && problem.errors.length > 0) {
        const firstWithId = problem.errors.find((e: any) => e.elementId);
        if (firstWithId?.elementId) {
          setHighlightElementId(firstWithId.elementId);
        }
      }
    } finally {
      setPublishing(false);
    }
  };

  return (
    <div className="process-editor">
      <div className="editor-toolbar">
        <strong>Редактор процессов</strong>
        <button type="button" disabled={publishing || archiving} onClick={newProcess}>Новый процесс</button>
        <label>
          Определение:{' '}
          <select value={selectedKey} disabled={publishing || archiving} onChange={(e) => e.target.value ? setSelectedKey(e.target.value) : newProcess()}>
            <option value="">Новый процесс</option>
            {definitions.map((d: any) => (
              <option key={d.key} value={d.key}>{d.key} (v{d.latestVersion})</option>
            ))}
          </select>
        </label>
        {creating && <>
          <label>Ключ процесса <input value={draftKey} onChange={event => setDraftKey(event.target.value)} placeholder="purchase-approval" maxLength={63} /></label>
          <label>Название процесса <input value={draftName} onChange={event => setDraftName(event.target.value)} maxLength={120} /></label>
        </>}
        {!creating && versions.length > 0 && (
          <label>
            Версия:{' '}
            <select value={selectedVersion ?? ''} onChange={(e) => setSelectedVersion(Number(e.target.value))}>
              {versions.map((v: any) => <option key={v} value={v}>v{v}</option>)}
            </select>
          </label>
        )}
        <button onClick={handlePublish} disabled={publishing || archiving || !xml || (creating && !validDraft)} style={{ padding: '4px 12px' }}>
          {publishing ? 'Публикация…' : 'Опубликовать'}
        </button>
        {!creating && <button type="button" className="danger" disabled={publishing || archiving}
          onClick={() => void archiveProcess()}>{archiving ? 'Удаляем…' : 'Удалить сценарий'}</button>}
        {successMessage && <span style={{ color: '#2f855a' }}>{successMessage}</span>}
      </div>

      {publishError && (
        <div style={{ margin: '8px 16px', padding: 12, background: '#fff5f5', border: '1px solid #feb2b2', borderRadius: 4, color: '#c53030' }}>
          <strong>{publishError.title}</strong> (HTTP {publishError.status})
          {publishError.detail && <p style={{ margin: '4px 0 0' }}>{publishError.detail}</p>}
          {publishError.errors && publishError.errors.length > 0 && (
            <ul style={{ margin: '8px 0 0', paddingLeft: 20 }}>
              {publishError.errors.map((e: any, i: number) => (
                <li key={i}>
                  <code>{e.code}</code>: {e.message}
                  {e.elementId && (
                    <button onClick={() => setHighlightElementId(e.elementId!)} style={{ marginLeft: 8, fontSize: 11, cursor: 'pointer' }}>
                      Выделить {e.elementId}
                    </button>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      <div className="editor-workspace">
        <div className="editor-canvas">
          <BpmnModeler
            ref={modelerRef}
            xml={xml}
            onChange={setXml}
            onElementSelect={setSelectedElement}
            highlightElementId={highlightElementId}
          />
        </div>
        <button type="button" className="editor-properties-toggle" aria-expanded={showProperties} aria-controls="editor-properties" onClick={() => setShowProperties(open => !open)}>{showProperties ? 'Скрыть свойства' : 'Свойства элемента'}</button>
        <aside id="editor-properties" className={showProperties ? 'editor-properties is-open' : 'editor-properties'}>
          <NodeProperties
            element={selectedElement}
            nodeSettings={nodeSettings}
            transitionSettings={transitionSettings}
            onNodeSettingsChange={handleNodeSettingsChange}
            onTransitionSettingsChange={handleTransitionSettingsChange}
            onDefaultFlowChange={handleDefaultFlowChange}
          />
        </aside>
      </div>
    </div>
  );
};

export default EditorPage;