import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { apiURL, assertStatus, command, complete, getInstance, publish, restart, start, tasks, validRequest } from './stand';

test('SQLite удаляет свободную роль и архивирует сценарий без потери открытых задач', async ({ request }) => {
  const role = 'removable-' + randomUUID().slice(0, 8);
  const admin = { 'X-User-Id': 'supervisor' };
  const author = { 'X-User-Id': 'student' };
  const base = (path: string) => apiURL + '/api/' + path;
  const deletion = (path: string, headers = admin) => request.delete(base(path), { headers });
  await assertStatus(await request.post(base('roles'), {
    headers: admin, data: { id: role, name: 'Свободная роль', permissions: [] },
  }), 201);
  await assertStatus(await deletion('roles/' + role, author), 403);
  await assertStatus(await deletion('roles/executor'), 409);
  await assertStatus(await deletion('roles/' + role), 204);

  const definition = await publish(request, 'archive-' + role);
  const { key: definitionKey, version } = definition;
  const body = command({ definitionKey, version, input: validRequest });
  const launched = await start(request, body);
  await assertStatus(launched, 201);
  const { id } = await launched.json();
  await expect.poll(async () => (await tasks(request, 'secretary', id)).length).toBe(1);

  await assertStatus(await deletion('definitions/' + definitionKey, author), 403);
  await assertStatus(await deletion('definitions/' + definitionKey), 204);
  await assertStatus(await start(request, command({ definitionKey, version, input: validRequest })), 409);
  await assertStatus(await start(request, body), 201);
  await restart(request, 'api');

  const catalog = await request.get(base('definitions'), { headers: author });
  await assertStatus(catalog, 200);
  expect(await catalog.json()).not.toContainEqual(expect.objectContaining({ key: definitionKey }));
  await assertStatus(await request.get(base(`definitions/${definitionKey}/versions/${version}`), { headers: author }), 200);
  const roles = await request.get(base('roles'), { headers: admin });
  await assertStatus(roles, 200);
  expect(await roles.json()).not.toContainEqual(expect.objectContaining({ id: role }));

  for (const actor of ['secretary', 'supervisor'] as const) {
    const [task] = await tasks(request, actor, id);
    await assertStatus(await complete(request, actor, task.id), 200);
  }
  expect(await getInstance(request, id)).toMatchObject({ status: 'Completed', outcome: 'Approved' });
});
