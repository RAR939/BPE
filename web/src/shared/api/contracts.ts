export type DemoUserId = string
export type ProcessPermission = 'start-process' | 'publish-process' | 'manage-instances' | 'manage-users'
export interface ProcessRole { id: string; name: string; permissions: ProcessPermission[] }
export interface DemoUser { id: string; name: string; role: string }
export type JsonScalar = string | number | boolean | null
export type JsonValue = JsonScalar | JsonObject | JsonValue[]
export interface JsonObject { [key: string]: JsonValue }
export type InstanceStatus = 'Running' | 'Paused' | 'Completed' | 'Cancelled' | 'Failed'
export type TaskStatus = 'Open' | 'Completed' | 'Cancelled'
export type HistoryKind = 'Started' | 'FlowTaken' | 'TaskAssigned' | 'TaskCompleted' |
  'ServiceRequested' | 'ServiceCompleted' | 'Paused' | 'Resumed' | 'Completed' | 'Cancelled' | 'Failed'
export interface DefinitionSummary { key: string; name: string; latestVersion: number }
export interface Definition {
  key: string; version: number; name: string; bpmnXml: string
  nodeSettings: JsonObject; transitionSettings: JsonObject; publishedAt: string
}
export interface Instance {
  id: string; definitionKey: string; version: number; status: InstanceStatus
  activeNodeIds: string[]; revision: number; outcome: string | null
  input: JsonObject; results: JsonObject; createdBy: string
}
export interface Task {
  id: string; instanceId: string; nodeId: string; assigneeId: string
  status: TaskStatus; result: JsonObject | null
}
export interface HistoryItem {
  sequence: number; kind: HistoryKind; at: string; actorId: string; status: InstanceStatus
  nodeId: string | null; fromNodeId: string | null; toNodeId: string | null; taskId: string | null
}
export interface InstanceCommandRequest { commandId: string }
export interface PublishRequest extends InstanceCommandRequest {
  bpmnXml: string; nodeSettings: JsonObject; transitionSettings: JsonObject; createOnly?: boolean
}
export interface StartRequest extends InstanceCommandRequest {
  definitionKey: string; version: number; input: JsonObject
}
export interface CompleteTaskRequest extends InstanceCommandRequest { result: JsonObject }
export interface ApiProblem {
  type: string; title: string; status: number; detail: string; code: string
  errors?: { code: string; message: string; elementId: string | null }[]
}
