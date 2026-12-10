import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';

const baseURL = process.env.BPE_API_URL ?? 'http://127.0.0.1:8080';
const definitionURL = new URL('./definitions/department-approval', import.meta.url);
const [settings, bpmnXml, data] = await Promise.all([
  readFile(new URL(definitionURL.href + '.json'), 'utf8').then(JSON.parse),
  readFile(new URL(definitionURL.href + '.bpmn'), 'utf8'),
  readFile(new URL('./data/requests.json', import.meta.url), 'utf8').then(JSON.parse),
]);
const { definitionKey, nodeSettings, transitionSettings } = settings;
const publisher = data.users.find(user => user.id === 'supervisor');
if (!publisher) throw new Error('В демоданных отсутствует пользователь supervisor.');

const response = await fetch(new URL(`/api/definitions/${encodeURIComponent(definitionKey)}/versions`, baseURL), {
  method: 'POST',
  headers: { 'Content-Type': 'application/json', 'X-User-Id': publisher.id },
  body: JSON.stringify({ commandId: randomUUID(), bpmnXml, nodeSettings, transitionSettings }),
  signal: AbortSignal.timeout(15_000),
});
if (response.status !== 201) {
  throw new Error(`Публикация вернула HTTP ${response.status}: ${await response.text()}`);
}
const { version } = await response.json();
if (!Number.isInteger(version) || version < 1) throw new Error('API не вернул номер версии.');
console.log(`${definitionKey}: версия ${version}`);
