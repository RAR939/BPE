export type DemoUserId = 'student' | 'secretary' | 'supervisor';

export interface DefinitionSummary {
  key: string;
  name: string;
  latestVersion: number;
}

export interface Definition {
  key: string;
  version: number;
  name: string;
  bpmnXml: string;
  nodeSettings: Record<string, any>;
  transitionSettings: Record<string, any>;
  publishedAt: string;
}

export interface PublishRequest {
  commandId: string;
  bpmnXml: string;
  nodeSettings: Record<string, any>;
  transitionSettings: Record<string, any>;
}

export interface ApiProblem {
  type: string;
  title: string;
  status: number;
  detail: string;
  code: string;
  errors?: Array<{
    code: string;
    message: string;
    elementId: string | null;
  }>;
}

export interface Instance {
  id: string;
  definitionKey: string;
  version: number;
  status: string;
  activeNodeIds: string[];
  revision: number;
  outcome: string | null;
  input: Record<string, any>;
  results: Record<string, any>;
  createdBy: string;
}

export interface Task {
  id: string;
  instanceId: string;
  nodeId: string;
  assigneeId: string;
  status: string;
  result: Record<string, any> | null;
}

export interface HistoryItem {
  sequence: number;
  kind: string;
  at: string;
  actorId: string;
  status: string;
  nodeId: string | null;
  fromNodeId: string | null;
  toNodeId: string | null;
  taskId: string | null;
}