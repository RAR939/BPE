import type { ApiProblem, ProcessRole, DemoUser, DemoUserId, DefinitionSummary, Definition, Instance, Task, HistoryItem,
  PublishRequest, StartRequest, CompleteTaskRequest, InstanceCommandRequest } from './contracts'

export class ApiError extends Error {
  readonly status: number
  readonly problem: ApiProblem
  constructor(problem: ApiProblem) {
    super(problem.detail || problem.title)
    this.problem = problem
    this.name = 'ApiError'
    this.status = problem.status
  }
}
const segment = encodeURIComponent
export function createApiClient(getUserId: () => DemoUserId) {
  async function request<T>(path: string, body?: object, method = body === undefined ? 'GET' : 'POST'): Promise<T> {
    let response: Response
    try {
      response = await fetch(path, {
        method,
        headers: { Accept: 'application/json, application/problem+json', 'X-User-Id': getUserId(),
          ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
        ...(body === undefined ? { cache: 'no-store' as const } : { body: JSON.stringify(body) }),
      })
    } catch (error) {
      throw new ApiError({ type: 'about:blank', title: 'Ошибка сети', status: 0,
        detail: error instanceof Error ? error.message : String(error), code: 'network_error' })
    }
    if (response.status === 204) return undefined as T
    let data: unknown
    try { data = await response.json() } catch { data = undefined }
    if (!response.ok) {
      const p = typeof data === 'object' && data !== null ? data as Partial<ApiProblem> : {}
      throw new ApiError({ type: p.type ?? 'about:blank', title: p.title ?? `HTTP ${response.status}`,
        status: response.status, detail: p.detail ?? response.statusText, code: p.code ?? 'http_error',
        ...(Array.isArray(p.errors) ? { errors: p.errors } : {}) })
    }
    if (data === undefined) throw new ApiError({ type: 'about:blank', title: 'Некорректный ответ API',
      status: response.status, detail: 'Ожидался JSON.', code: 'invalid_response' })
    return data as T
  }
  const instance = (id: string) => `/api/instances/${segment(id)}`
  return {
    deleteRole: (id: string) => request<void>('/api/roles/' + segment(id), undefined, 'DELETE'),
    deleteDefinition: (key: string) => request<void>('/api/definitions/' + segment(key), undefined, 'DELETE'),
    listRoles: () => request<ProcessRole[]>('/api/roles'),
    createRole: (role: ProcessRole) => request<ProcessRole>('/api/roles', role),
    deleteUser: (id: string) => request<void>('/api/users/' + segment(id), undefined, 'DELETE'),
    changeUserRole: (id: string, role: string) => request<DemoUser>('/api/users/' + segment(id) + '/role', { role }, 'PATCH'),
    listUsers: () => request<DemoUser[]>('/api/users'),
    createUser: (user: DemoUser) => request<DemoUser>('/api/users', user),
    listDefinitions: () => request<DefinitionSummary[]>('/api/definitions'),
    getDefinition: (key: string, version: number) => request<Definition>(`/api/definitions/${segment(key)}/versions/${version}`),
    publishDefinition: (key: string, body: PublishRequest) => request<Definition>(`/api/definitions/${segment(key)}/versions`, body),
    startInstance: (body: StartRequest) => request<Instance>('/api/instances', body),
    getInstance: (id: string) => request<Instance>(instance(id)),
    getHistory: (id: string) => request<HistoryItem[]>(`${instance(id)}/history`),
    listTasks: (assigneeId: DemoUserId) => request<Task[]>(`/api/tasks?assigneeId=${segment(assigneeId)}`),
    completeTask: (id: string, body: CompleteTaskRequest) => request<Instance>(`/api/tasks/${segment(id)}/complete`, body),
    pauseInstance: (id: string, body: InstanceCommandRequest) => request<Instance>(`${instance(id)}/pause`, body),
    resumeInstance: (id: string, body: InstanceCommandRequest) => request<Instance>(`${instance(id)}/resume`, body),
    cancelInstance: (id: string, body: InstanceCommandRequest) => request<Instance>(`${instance(id)}/cancel`, body),
  }
}
export type ApiClient = ReturnType<typeof createApiClient>
