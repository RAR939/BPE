import React, { useEffect, useState } from 'react';
import { useUser } from '../shared/user';

interface NodePropertiesProps {
  element: any | null;
  nodeSettings: Record<string, any>;
  transitionSettings: Record<string, any>;
  onNodeSettingsChange: (nodeId: string, settings: Record<string, any>) => void;
  onTransitionSettingsChange: (flowId: string, settings: Record<string, any>) => void;
  onDefaultFlowChange: (gatewayId: string, flowId: string) => void;
}

export const NodeProperties: React.FC<NodePropertiesProps> = ({
  element,
  nodeSettings,
  transitionSettings,
  onNodeSettingsChange,
  onTransitionSettingsChange,
  onDefaultFlowChange,
}) => {
  const { users } = useUser();
  const [conditionText, setConditionText] = useState('');
  const [conditionError, setConditionError] = useState<string | null>(null);

  const bpmnType = element?.businessObject?.$type;
  const id = element?.id;

  // Синхронизация condition при выборе перехода
  useEffect(() => {
    if (bpmnType === 'bpmn:SequenceFlow' && id) {
      const existing = transitionSettings[id]?.condition;
      setConditionText(existing ? JSON.stringify(existing, null, 2) : '');
      setConditionError(null);
    }
  }, [id, bpmnType, transitionSettings]);

  if (!element || !id) {
    return (
      <div style={{ padding: 16, color: '#666' }}>
        Выберите элемент на схеме
      </div>
    );
  }

  // --- UserTask: assigneeId ---
  if (bpmnType === 'bpmn:UserTask') {
    const current = nodeSettings[id]?.assigneeId ?? '';
    return (
      <div style={{ padding: 16 }}>
        <h4>Пользовательская задача</h4>
        <label style={{ display: 'block', marginBottom: 8 }}>
          Исполнитель (assigneeId)
          <select
            value={current}
            onChange={(e) => {
              const val = e.target.value;
              onNodeSettingsChange(id, {
                ...nodeSettings[id],
                assigneeId: val || undefined,
              });
            }}
            style={{ display: 'block', width: '100%', marginTop: 4 }}
          >
            <option value="">— выберите —</option>
            {current && !users.some(user => user.id === current) && <option value={current}>{current}</option>}
            {users.map(user => <option key={user.id} value={user.id}>{user.name} ({user.id})</option>)}
          </select>
        </label>
        <div style={{ fontSize: 12, color: '#888' }}>ID: {id}</div>
      </div>
    );
  }

  // --- ServiceTask: actionKey ---
  if (bpmnType === 'bpmn:ServiceTask') {
    const current = nodeSettings[id]?.actionKey ?? '';
    return (
      <div style={{ padding: 16 }}>
        <h4>Сервисная задача</h4>
        <label style={{ display: 'block', marginBottom: 8 }}>
          Ключ действия (actionKey)
          <input type="text"
            value={current}
            onChange={(e) => {
              const val = e.target.value;
              onNodeSettingsChange(id, {
                ...nodeSettings[id],
                actionKey: val || undefined,
              });
            }}
            style={{ display: 'block', width: '100%', marginTop: 4 }}
          />
        </label>
        <div style={{ fontSize: 12, color: '#888' }}>ID: {id}</div>
      </div>
    );
  }

  // --- ExclusiveGateway: default flow ---
  if (bpmnType === 'bpmn:ExclusiveGateway') {
    const outgoing = element.outgoing ?? [];
    const currentDefault = element.businessObject?.default?.id ?? '';
    return (
      <div style={{ padding: 16 }}>
        <h4>Эксклюзивный шлюз</h4>
        <label style={{ display: 'block', marginBottom: 8 }}>
          Выход по умолчанию
          <select
            value={currentDefault}
            onChange={(e) => {
              const flowId = e.target.value;
              if (flowId) onDefaultFlowChange(id, flowId);
            }}
            style={{ display: 'block', width: '100%', marginTop: 4 }}
          >
            <option value="">— не выбран —</option>
            {outgoing.map((flow: any) => (
              <option key={flow.id} value={flow.id}>
                {flow.id} (→ {flow.target?.id})
              </option>
            ))}
          </select>
        </label>
        <p style={{ fontSize: 12, color: '#888' }}>
          Атрибут <code>default</code> записывается в BPMN XML.
        </p>
      </div>
    );
  }

  // --- SequenceFlow: condition ---
  if (bpmnType === 'bpmn:SequenceFlow') {
    const applyCondition = () => {
      if (!conditionText.trim()) {
        onTransitionSettingsChange(id, {});
        setConditionError(null);
        return;
      }
      try {
        const parsed = JSON.parse(conditionText);
        onTransitionSettingsChange(id, { condition: parsed });
        setConditionError(null);
      } catch {
        setConditionError('Некорректный JSON');
      }
    };

    return (
      <div style={{ padding: 16 }}>
        <h4>Переход (Sequence Flow)</h4>
        <label style={{ display: 'block', marginBottom: 4 }}>
          Условие (JSON)
        </label>
        <textarea
          rows={8}
          value={conditionText}
          onChange={(e) => setConditionText(e.target.value)}
          onBlur={applyCondition}
          style={{
            width: '100%',
            fontFamily: 'monospace',
            fontSize: 12,
            borderColor: conditionError ? '#e53e3e' : undefined,
          }}
        />
        {conditionError && (
          <div style={{ color: '#e53e3e', fontSize: 12, marginTop: 4 }}>
            {conditionError}
          </div>
        )}
        <p style={{ fontSize: 12, color: '#888' }}>
          Пример: <code>{'{"field":"input.x","operator":"eq","value":1}'}</code>
          <br />
          Группа: <code>{'{"all":[{"field":"input.a","operator":"eq","value":true}]}'}</code>
        </p>
        <div style={{ fontSize: 12, color: '#888', marginTop: 8 }}>ID: {id}</div>
      </div>
    );
  }

  // Остальные элементы
  return (
    <div style={{ padding: 16, color: '#666' }}>
      <p>Элемент: <strong>{bpmnType ?? 'неизвестно'}</strong></p>
      <div style={{ fontSize: 12, color: '#888' }}>ID: {id}</div>
    </div>
  );
};

export default NodeProperties;