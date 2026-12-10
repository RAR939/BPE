import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { apiURL, assertStatus, command, restart } from './stand';

test('администратор создаёт роль, пользователя и процесс из редактора', async ({ page, request }) => {
  const suffix = randomUUID().slice(0, 8);
  const userId = 'reviewer-' + suffix;
  const key = 'demo-process-' + suffix;
  const roleId = 'designer-' + suffix;

  await page.addInitScript(() => localStorage.setItem('bpe.userId', 'supervisor'));
  await page.goto('/users');
  await page.getByLabel('ID роли').fill(roleId);
  await page.getByLabel('Название роли').fill('Проектировщик процесса');
  await page.getByRole('checkbox', { name: 'Публиковать схемы' }).check();
  await page.getByRole('button', { name: 'Добавить роль' }).click();
  await expect(page.getByLabel('Роль', { exact: true }).locator('option', { hasText: 'Проектировщик процесса' })).toHaveCount(1);
  await page.getByLabel('ID пользователя').fill(userId);
  await page.getByLabel('Имя', { exact: true }).fill('Новый проверяющий');
  await page.getByLabel('Роль', { exact: true }).selectOption(roleId);
  await page.getByRole('button', { name: 'Добавить пользователя' }).click();
  await expect(page.getByLabel('Демопользователь').locator('option', { hasText: userId })).toHaveCount(1);

  await page.getByRole('link', { name: 'Редактор' }).click();
  await page.getByRole('button', { name: 'Новый процесс' }).click();
  await page.getByLabel('Ключ процесса').fill(key);
  await page.getByLabel('Название процесса').fill('Новый процесс BPE');
  await page.locator('[data-element-id="Start"]').waitFor();
  const published = page.waitForResponse(response => response.url().includes('/definitions/' + key + '/versions') &&
    response.request().method() === 'POST');
  await page.getByRole('button', { name: 'Опубликовать', exact: true }).click();
  expect((await published).status()).toBe(201);

  const headers = { 'X-User-Id': 'supervisor' };
  const path = apiURL + '/api/definitions/' + key + '/versions';
  const original = await request.get(path + '/1', { headers });
  await assertStatus(original, 200);
  const { bpmnXml, nodeSettings, transitionSettings, name } = await original.json();
  expect(name).toBe('Новый процесс BPE');
  await assertStatus(await request.post(path, {
    headers, data: command({ bpmnXml, nodeSettings, transitionSettings, createOnly: true }),
  }), 409);

  await assertStatus(await request.post(apiURL + '/api/users', {
    headers: { 'X-User-Id': userId },
    data: { id: 'forbidden-' + suffix, name: 'Недопустимый пользователь', role: 'initiator' },
  }), 403);

  const newFlow = bpmnXml.replace(/<bpmn:sequenceFlow[^>]*id="Finish"[^>]*\/>/,
    '<bpmn:userTask id="Review" /><bpmn:sequenceFlow id="ReviewStart" sourceRef="Start" targetRef="Review" />' +
    '<bpmn:sequenceFlow id="ReviewEnd" sourceRef="Review" targetRef="End" />');
  const next = await request.post(path, {
    headers: { 'X-User-Id': userId }, data: command({ bpmnXml: newFlow, nodeSettings: { Review: { assigneeId: userId } }, transitionSettings: {} }),
  });
  await assertStatus(next, 201);
  expect((await next.json()).version).toBe(2);

  const started = await request.post(apiURL + '/api/instances', {
    headers: { 'X-User-Id': 'student' },
    data: command({ definitionKey: key, version: 2, input: {} }),
  });
  await assertStatus(started, 201);
  const { id } = await started.json();

  await page.goto('/editor');
  await page.getByLabel('Определение').selectOption(key);
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Удалить сценарий', exact: true }).click();
  await expect(page.getByText('Сценарий удалён из списка')).toBeVisible();
  const catalog = await request.get(apiURL + '/api/definitions', { headers });
  expect(await catalog.json()).not.toContainEqual(expect.objectContaining({ key }));
  await assertStatus(await request.post(apiURL + '/api/instances', {
    headers: { 'X-User-Id': 'student' },
    data: command({ definitionKey: key, version: 2, input: {} }),
  }), 409);

  const spareRole = 'unused-' + suffix;
  await assertStatus(await request.post(apiURL + '/api/roles', {
    headers, data: { id: spareRole, name: 'Свободная тестовая роль', permissions: [] },
  }), 201);
  await assertStatus(await request.delete(apiURL + '/api/roles/' + roleId, { headers }), 409);
  await assertStatus(await request.delete(apiURL + '/api/roles/administrator', { headers }), 409);
  await page.goto('/users');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Удалить роль Свободная тестовая роль' }).click();
  await expect(page.getByText(spareRole, { exact: true })).toHaveCount(0);

  await restart(request, 'api');
  await assertStatus(await request.get(path + '/2', { headers }), 200);
  const remaining = await request.get(apiURL + '/api/roles', { headers });
  expect(await remaining.json()).not.toContainEqual(expect.objectContaining({ id: spareRole }));
  const customHeaders = { 'X-User-Id': userId };
  const roles = await request.get(apiURL + '/api/roles', { headers: customHeaders });
  await assertStatus(roles, 200);
  expect(await roles.json()).toContainEqual({ id: roleId, name: 'Проектировщик процесса', permissions: ['publish-process'] });
  await assertStatus(await request.post(apiURL + '/api/instances', {
    headers: customHeaders, data: command({ definitionKey: key, version: 2, input: {} }),
  }), 403);
  await assertStatus(await request.patch(apiURL + '/api/users/supervisor/role', {
    headers, data: { role: 'executor' },
  }), 409);
  await assertStatus(await request.patch(apiURL + '/api/users/' + userId + '/role', {
    headers: customHeaders, data: { role: 'administrator' },
  }), 403);

  await page.goto('/users');
  const rolePicker = page.getByLabel('Роль пользователя Новый проверяющий (' + userId + ')', { exact: true });
  await expect(rolePicker).toHaveValue(roleId);
  await rolePicker.selectOption('executor');
  await page.getByRole('button', { name: 'Сохранить роль', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Сохранить роль', exact: true })).toHaveCount(0);
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Удалить роль Проектировщик процесса', exact: true }).click();
  await expect(page.getByText(roleId, { exact: true })).toHaveCount(0);

  const directory = await request.get(apiURL + '/api/users', { headers });
  expect(await directory.json()).toContainEqual({ id: userId, name: 'Новый проверяющий', role: 'executor' });
  const open = await request.get(apiURL + '/api/tasks?assigneeId=' + userId, { headers: { 'X-User-Id': userId } });
  await assertStatus(open, 200);
  const [task] = await open.json();
  expect(task).toMatchObject({ instanceId: id, assigneeId: userId, nodeId: 'Review' });
  await assertStatus(await request.delete(apiURL + '/api/users/' + userId, { headers }), 409);
  const result = await request.post(apiURL + '/api/tasks/' + encodeURIComponent(task.id) + '/complete', {
    headers: { 'X-User-Id': userId }, data: command({ result: { approved: true } }),
  });
  await assertStatus(result, 200);
  expect((await result.json()).status).toBe('Completed');

  await page.goto('/users');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Удалить пользователя Новый проверяющий (' + userId + ')', exact: true }).click();
  await expect(page.getByText(userId, { exact: true })).toHaveCount(0);
  await assertStatus(await request.get(apiURL + '/api/users', { headers: { 'X-User-Id': userId } }), 401);
  await assertStatus(await request.post(apiURL + '/api/users', {
    headers, data: { id: userId, name: 'Повторный ID', role: 'executor' },
  }), 409);

  const oldInstance = await request.get(apiURL + '/api/instances/' + id, { headers });
  expect((await oldInstance.json()).results.Review).toEqual({ approved: true });
  const audit = await request.get(apiURL + '/api/instances/' + id + '/history', { headers });
  await assertStatus(audit, 200);
  expect(await audit.json()).toContainEqual(expect.objectContaining({
    kind: 'TaskCompleted', actorId: userId, nodeId: 'Review', taskId: task.id,
  }));
});
