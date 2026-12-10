import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { expect, type APIRequestContext, type APIResponse } from '@playwright/test';

const root = new URL('../../', import.meta.url);
const fixture = new URL('demo/', root);
const settings = JSON.parse(readFileSync(new URL('definitions/department-approval.json', fixture), 'utf8'));
const bpmnXml = readFileSync(new URL('definitions/department-approval.bpmn', fixture), 'utf8');
const demo = JSON.parse(readFileSync(new URL('data/requests.json', fixture), 'utf8'));

export const definitionKey: string = settings.definitionKey;
export const [validRequest, invalidRequest]: { title: string; description: string }[] = demo.requests;
export const apiURL = process.env.BPE_API_URL!;
export const serviceURL = process.env.BPE_DEMO_SERVICE_URL!;
export const storeMode = process.env.BPE_STORE_MODE ?? 'Sqlite';

type User = 'student' | 'secretary' | 'supervisor';
const headers = (user: User) => ({ 'X-User-Id': user });
const segment = encodeURIComponent;
const instancePath = (id: string) => `/api/instances/${segment(id)}`;

export function command(fields: Record<string, unknown> = {}) {
  return { commandId: randomUUID(), ...fields };
}

export async function assertStatus(response: APIResponse, status: number) {
  expect(response.status(), `${response.url()}\n${await response.text()}`).toBe(status);
}

export async function publish(request: APIRequestContext, key = definitionKey) {
  const { nodeSettings, transitionSettings } = settings;
  const response = await request.post(`${apiURL}/api/definitions/${segment(key)}/versions`, {
    headers: headers('supervisor'),
    data: command({ bpmnXml, nodeSettings, transitionSettings }),
  });
  await assertStatus(response, 201);
  return response.json();
}

export function start(request: APIRequestContext, data: object) {
  return request.post(`${apiURL}/api/instances`, { headers: headers('student'), data });
}

export async function getInstance(request: APIRequestContext, id: string) {
  const response = await request.get(apiURL + instancePath(id), { headers: headers('student') });
  await assertStatus(response, 200);
  return response.json();
}

export async function history(request: APIRequestContext, id: string): Promise<{ kind: string; sequence: number; at: string }[]> {
  const response = await request.get(`${apiURL}${instancePath(id)}/history`, { headers: headers('student') });
  await assertStatus(response, 200);
  return response.json();
}

export async function tasks(request: APIRequestContext, user: 'secretary' | 'supervisor', instanceId: string) {
  const response = await request.get(`${apiURL}/api/tasks`, { headers: headers(user), params: { assigneeId: user } });
  await assertStatus(response, 200);
  const items: { id: string; instanceId: string; nodeId: string; status: string }[] = await response.json();
  return items.filter(task => task.instanceId === instanceId);
}

export function complete(request: APIRequestContext, user: User, id: string, data = command({ result: { approved: true } })) {
  return request.post(`${apiURL}/api/tasks/${segment(id)}/complete`, { headers: headers(user), data });
}

export function lifecycle(request: APIRequestContext, id: string, action: 'pause' | 'resume' | 'cancel') {
  return request.post(`${apiURL}${instancePath(id)}/${action}`, { headers: headers('student'), data: command() });
}

export async function restart(request: APIRequestContext, service: 'api' | 'test-service') {
  const override = process.env.BPE_RESTART_HOOK;
  const cwd = fileURLToPath(root);
  const supervisor = process.env.BPE_E2E_RESTART_URL;
  const token = process.env.BPE_E2E_RESTART_TOKEN;
  if (supervisor && token) {
    const response = await fetch(new URL(service, supervisor), {
      method: 'POST', headers: { Authorization: `Bearer ${token}` }, signal: AbortSignal.timeout(30_000),
    });
    if (!response.ok)
      throw new Error(`Could not restart ${service}: HTTP ${response.status} ${await response.text()}`);
  } else if (override) {
    execFileSync(override, [service], { cwd, stdio: 'inherit', timeout: 30_000 });
  } else {
    const project = process.env.COMPOSE_PROJECT_NAME;
    if (!project?.startsWith('bpe-e2e-')) throw new Error('A restart hook is required for external test stands.');
    execFileSync('docker', ['compose', '-p', project, 'restart', service], { cwd, stdio: 'inherit', timeout: 30_000 });
  }
  await expect.poll(async () => {
    try {
      const url = service === 'api' ? `${apiURL}/api/definitions` : `${serviceURL}/health`;
      const response = await request.get(url, { headers: headers('supervisor'), timeout: 2_000 });
      return response.status();
    } catch {
      return 0;
    }
  }).toBe(200);
}
