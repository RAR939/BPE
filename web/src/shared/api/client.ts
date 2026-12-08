import { DemoUserId, Definition, DefinitionSummary, PublishRequest, ApiProblem } from './contracts';

export class ApiError extends Error {
  public problem: ApiProblem;
  public status: number;

  constructor(status: number, problem: ApiProblem) {
    super(problem.title || 'API Error');
    this.status = status;
    this.problem = problem;
  }
}

export const createApiClient = (getUserId: () => DemoUserId) => {
  const baseUrl = '/api';

  const request = async <T>(path: string, options: RequestInit = {}): Promise<T> => {
    const headers = new Headers(options.headers || {});
    headers.set('X-User-Id', getUserId());
    if (options.body) {
      headers.set('Content-Type', 'application/json');
    }

    const response = await fetch(`${baseUrl}${path}`, { ...options, headers });

    if (!response.ok) {
      let problem: ApiProblem;
      try {
        problem = await response.json();
      } catch {
        problem = {
          type: 'about:blank',
          title: 'Ошибка сети',
          status: response.status,
          detail: 'Не удалось разобрать ответ сервера',
          code: 'network_error',
        };
      }
      throw new ApiError(response.status, problem);
    }

    return response.json();
  };

  return {
    listDefinitions: () => request<DefinitionSummary[]>('/definitions'),
    getDefinition: (key: string, version: number) => 
      request<Definition>(`/definitions/${encodeURIComponent(key)}/versions/${version}`),
    publishDefinition: (key: string, data: PublishRequest) =>
      request<Definition>(`/definitions/${encodeURIComponent(key)}/versions`, {
        method: 'POST',
        body: JSON.stringify(data),
      }),
  };
};