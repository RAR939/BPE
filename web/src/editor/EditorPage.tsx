import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { BpmnModeler, BpmnModelerHandle } from './BpmnModeler';
import { NodeProperties } from './NodeProperties';
import { createApiClient } from '../shared/api/client';
import type {
  DefinitionSummary,
  Definition,
  PublishRequest,
  ApiProblem,
} from '../shared/api/contracts';

const EMPTY_BPMN_XML = `<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" id="Definitions_1" targetNamespace="http://bpmn.io/schema/bpmn" exporter="bpmn-js" exporterVersion="17.0.0">
  <bpmn:process id="Process_1" isExecutable="false" />
  <bpmndi:BPMNDiagram id="BPMNDiagram_1">
    <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1" />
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
  const api = useMemo(() => createApiClient(() => 'supervisor'), []);
  const modelerRef = useRef<BpmnModelerHandle>(null);

  const [definitions, setDefinitions] = useState<DefinitionSummary[]>([]);
  const [selectedKey, setSelectedKey] = useState<string>('');
  const [versions, setVersions] = useState<number[]>([]);
  const [selectedVersion, setSelectedVersion] = useState<number | null>(null);

  const [definition, setDefinition] = useState<Definition | null>(null);
  const [xml, setXml] = useState<string>(EMPTY_BPMN_XML);
  const [nodeSettings, setNodeSettings] = useState<Record<string, any>>({});
  const [transitionSettings, setTransitionSettings] = useState<Record<string, any>>({});

  const [selectedElement, setSelectedElement] = useState<any | null>(null);

  const [publishing, setPublishing] = useState(false);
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
        setDefinition(def);
        setXml(def.bpmnXml || EMPTY_BPMN_XML);
        setNodeSettings(def.nodeSettings ?? {});
        setTransitionSettings(def.transitionSettings ?? {});
        setSelectedElement(null);
        setHighlightElementId(null);
        setPublishError(null);
        setSuccessMessage(null);
      })
      .catch(() => {
        if (!cancelled) setDefinition(null);
      });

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

  const handlePublish = async () => {
    if (!modelerRef.current) return;
    setPublishing(true);
    setPublishError(null);
    setSuccessMessage(null);
    setHighlightElementId(null);

    try {
      const currentXml = await modelerRef.current.exportXml();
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
        bpmnXml: currentXml,
        nodeSettings: cleanedNodeSettings,
        transitionSettings: cleanedTransitionSettings,
      };

      const key = selectedKey || 'new-process';
      const published = await api.publishDefinition(key, request);

      setSuccessMessage(`Опубликована версия ${published.version}`);
      setDefinition(published);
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
    <div style={{ display: 'flex', flexDirection: 'column', height: '100vh', fontFamily: 'sans-serif' }}>
      <div style={{ display: 'flex', gap: 12, alignItems: 'center', padding: '8px 16px', borderBottom: '1px solid #ddd', background: '#fafafa', flexWrap: 'wrap' }}>
        <strong>Редактор процессов</strong>
        <label>
          Определение:{' '}
          <select value={selectedKey} onChange={(e) => setSelectedKey(e.target.value)}>
            <option value="">— выберите —</option>
            {definitions.map((d: any) => (
              <option key={d.key} value={d.key}>{d.key} (v{d.latestVersion})</option>
            ))}
          </select>
        </label>
        {versions.length > 0 && (
          <label>
            Версия:{' '}
            <select value={selectedVersion ?? ''} onChange={(e) => setSelectedVersion(Number(e.target.value))}>
              {versions.map((v: any) => <option key={v} value={v}>v{v}</option>)}
            </select>
          </label>
        )}
        <button onClick={handlePublish} disabled={publishing || !xml} style={{ padding: '4px 12px' }}>
          {publishing ? 'Публикация…' : 'Опубликовать'}
        </button>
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

      <div style={{ display: 'flex', flex: 1, minHeight: 0 }}>
        <div style={{ flex: 1, position: 'relative' }}>
          <BpmnModeler
            ref={modelerRef}
            xml={xml}
            onChange={setXml}
            onElementSelect={setSelectedElement}
            highlightElementId={highlightElementId}
          />
        </div>
        <div style={{ width: 320, borderLeft: '1px solid #ddd', overflowY: 'auto', background: '#fff' }}>
          <NodeProperties
            element={selectedElement}
            nodeSettings={nodeSettings}
            transitionSettings={transitionSettings}
            onNodeSettingsChange={handleNodeSettingsChange}
            onTransitionSettingsChange={handleTransitionSettingsChange}
            onDefaultFlowChange={handleDefaultFlowChange}
          />
        </div>
      </div>
    </div>
  );
};

export default EditorPage;