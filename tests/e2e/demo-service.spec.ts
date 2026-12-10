import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { assertStatus, restart, serviceURL } from './stand';

test('демосервис сохраняет ответы и идентификаторы событий при повторе и перезапуске', async ({ request }) => {
  const instanceId = randomUUID();
  const jobId = `${instanceId}:ValidateRequest`;
  const eventId = `${instanceId}:1`;
  const payload = { jobId, instanceId, nodeId: 'ValidateRequest', input: { title: 'Тема', description: '' } };
  const failed = await request.post(`${serviceURL}/validate-request`, {
    headers: { 'Idempotency-Key': jobId, 'X-Demo-Fail': 'true' }, data: payload,
  });
  await assertStatus(failed, 503);

  const first = await request.post(`${serviceURL}/validate-request`, {
    headers: { 'Idempotency-Key': jobId }, data: payload,
  });
  await assertStatus(first, 200);
  expect(await first.json()).toEqual({ valid: true });

  const event = { eventId, instanceId, definitionKey: 'department-approval', version: 1, historyItem: { kind: 'Started' } };
  const sendEvent = () => request.post(`${serviceURL}/process-events`, {
    headers: { 'Idempotency-Key': eventId }, data: event,
  });
  const [firstEvent, secondEvent] = await Promise.all([sendEvent(), sendEvent()]);
  await assertStatus(firstEvent, 204);
  await assertStatus(secondEvent, 204);

  await restart(request, 'test-service');
  const replay = await request.post(`${serviceURL}/validate-request`, {
    headers: { 'Idempotency-Key': jobId }, data: { ...payload, input: { ...payload.input, title: '' } },
  });
  await assertStatus(replay, first.status());
  expect(await replay.text()).toBe(await first.text());
  await assertStatus(await sendEvent(), 204);
});
