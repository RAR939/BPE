import { expect, test, type APIRequestContext } from '@playwright/test';
import {
  assertStatus, command, complete, definitionKey, getInstance, history, invalidRequest,
  lifecycle, publish, restart, start, storeMode, tasks, validRequest,
} from './stand';

let version: number;

test.beforeAll(async ({ request }) => {
  version = (await publish(request)).version;
});

async function submit(request: APIRequestContext, input = validRequest) {
  const response = await start(request, command({ definitionKey, version, input }));
  await assertStatus(response, 201);
  return (await response.json()).id as string;
}

async function reachReviews(request: APIRequestContext, id: string) {
  await expect.poll(async () => (await getInstance(request, id)).activeNodeIds)
    .toEqual(['SecretaryReview', 'SupervisorReview']);
  const secretarial = await tasks(request, 'secretary', id);
  const supervisory = await tasks(request, 'supervisor', id);
  expect(secretarial).toEqual([expect.objectContaining({ nodeId: 'SecretaryReview', status: 'Open' })]);
  expect(supervisory).toEqual([expect.objectContaining({ nodeId: 'SupervisorReview', status: 'Open' })]);
  return { secretary: secretarial[0].id, supervisor: supervisory[0].id };
}

test('автоматическая проверка отклоняет заявку без темы', async ({ request }) => {
  const id = await submit(request, { ...invalidRequest, title: '   ' });
  await expect.poll(() => getInstance(request, id)).toMatchObject({
    status: 'Completed', outcome: 'Rejected', activeNodeIds: [], results: { ValidateRequest: { valid: false } },
  });
  expect((await history(request, id)).map(entry => entry.kind)).not.toContain('TaskAssigned');
});

test('параллельные команды и их повторы фиксируют одно завершение', async ({ request }) => {
  const data = command({ definitionKey, version, input: validRequest });
  const first = await start(request, data);
  await assertStatus(first, 201);
  const id = (await first.json()).id as string;
  const reviews = await reachReviews(request, id);
  const secretaryCommand = command({ result: { approved: true } });
  const supervisorCommand = command({ result: { approved: true } });

  const [secretaryResponse, supervisorResponse] = await Promise.all([
    complete(request, 'secretary', reviews.secretary, secretaryCommand),
    complete(request, 'supervisor', reviews.supervisor, supervisorCommand),
  ]);
  await assertStatus(secretaryResponse, 200);
  await assertStatus(supervisorResponse, 200);
  expect(await getInstance(request, id)).toMatchObject({ status: 'Completed', outcome: 'Approved', activeNodeIds: [] });
  const originalHistory = await history(request, id);
  expect(originalHistory.filter(entry => entry.kind === 'TaskCompleted')).toHaveLength(2);
  expect(originalHistory.filter(entry => entry.kind === 'Completed')).toHaveLength(1);
  expect(originalHistory.map(entry => entry.sequence)).toEqual(originalHistory.map((_, index) => index + 1));

  const replay = await complete(request, 'secretary', reviews.secretary, secretaryCommand);
  await assertStatus(replay, secretaryResponse.status());
  expect(await replay.text()).toBe(await secretaryResponse.text());

  const repeatedStart = await start(request, data);
  await assertStatus(repeatedStart, first.status());
  expect(await repeatedStart.text()).toBe(await first.text());
  const conflict = await start(request, { ...data, input: { ...validRequest, title: 'Другая тема' } });
  await assertStatus(conflict, 409);
  expect(await conflict.json()).toMatchObject({ code: 'command_conflict' });
  expect(await history(request, id)).toEqual(originalHistory);
});

test('пауза блокирует проверку, возобновление и отмена меняют состояние', async ({ request }) => {
  const id = await submit(request);
  const reviews = await reachReviews(request, id);
  await assertStatus(await lifecycle(request, id, 'pause'), 200);
  expect(await getInstance(request, id)).toMatchObject({ status: 'Paused' });
  const blocked = await complete(request, 'secretary', reviews.secretary);
  await assertStatus(blocked, 409);
  expect(await blocked.json()).toMatchObject({ code: 'invalid_state' });

  await assertStatus(await lifecycle(request, id, 'resume'), 200);
  await assertStatus(await complete(request, 'secretary', reviews.secretary), 200);
  expect(await getInstance(request, id)).toMatchObject({ status: 'Running' });
  expect(await tasks(request, 'secretary', id)).toEqual([]);
  expect(await tasks(request, 'supervisor', id)).toHaveLength(1);
  await assertStatus(await lifecycle(request, id, 'pause'), 200);
  await assertStatus(await lifecycle(request, id, 'cancel'), 200);
  expect(await getInstance(request, id)).toMatchObject({ status: 'Cancelled', activeNodeIds: [] });
  expect(await tasks(request, 'supervisor', id)).toEqual([]);
  await assertStatus(await complete(request, 'supervisor', reviews.supervisor), 409);
  expect((await history(request, id)).map(entry => entry.kind)).toEqual(
    expect.arrayContaining(['Paused', 'Resumed', 'Cancelled']),
  );
});

test('SQLite сохраняет незавершённую ветку и старую версию после перезапуска', async ({ request }) => {
  test.skip(storeMode.toLowerCase() !== 'sqlite', 'Проверка постоянного SQLite volume.');
  const id = await submit(request);
  const reviews = await reachReviews(request, id);
  await assertStatus(await complete(request, 'secretary', reviews.secretary), 200);
  const before = await history(request, id);
  const newer = await publish(request);
  expect(newer.version).toBe(version + 1);

  await restart(request, 'api');
  expect(await history(request, id)).toEqual(before);
  expect(await getInstance(request, id)).toMatchObject({ version, status: 'Running', outcome: null });
  expect(await tasks(request, 'secretary', id)).toEqual([]);
  expect(await tasks(request, 'supervisor', id)).toEqual([expect.objectContaining({ id: reviews.supervisor })]);
  const next = await start(request, command({ definitionKey, version: newer.version, input: invalidRequest }));
  await assertStatus(next, 201);
  expect(await next.json()).toMatchObject({ version: newer.version });
  const response = await complete(request, 'supervisor', reviews.supervisor, command({ result: { approved: false } }));
  await assertStatus(response, 200);
  expect(await response.json()).toMatchObject({ version, status: 'Completed', outcome: 'Rejected' });
});

test('студент запускает заявку, обе роли согласуют её в браузере', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('Определение').selectOption(definitionKey);
  await page.getByRole('combobox', { name: /^Версия/ }).selectOption(String(version));
  await page.getByLabel('Название заявки').fill(validRequest.title);
  await page.getByLabel('Описание').fill(validRequest.description);
  await page.getByRole('button', { name: 'Запустить' }).click();
  await page.waitForURL(/\/instances\/[^/]+$/);
  const instanceURL = page.url();
  const id = instanceURL.split('/').at(-1)!;
  await expect(page.getByText('Активные узлы: SecretaryReview, SupervisorReview')).toBeVisible();
  const diagram = page.getByLabel('BPMN-схема экземпляра');
  await expect(diagram.locator('[data-element-id="SecretaryReview"].bpe-active')).toBeVisible();
  await expect(diagram.locator('[data-element-id="SupervisorReview"].bpe-active')).toBeVisible();

  for (const [user, node] of [['secretary', 'SecretaryReview'], ['supervisor', 'SupervisorReview']]) {
    await page.getByLabel('Демопользователь').selectOption(user);
    await page.getByRole('link', { name: 'Задачи', exact: true }).click();
    const card = page.getByRole('article').filter({ hasText: `${id}:${node}` });
    await card.getByLabel('Решение').selectOption('true');
    await card.getByRole('button', { name: 'Завершить задачу' }).click();
    await expect(page.getByText('Актуальный экземпляр:', { exact: false })).toBeVisible();
    await expect(card).toHaveCount(0);
  }

  await page.getByLabel('Демопользователь').selectOption('student');
  await page.goto(instanceURL);
  await expect(page.getByTestId('instance-status')).toContainText('Completed');
  await expect(page.getByRole('definition').filter({ hasText: /^Approved$/ })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'История переходов' })).toBeVisible();
  await expect(page.getByRole('table').locator('tbody td:nth-child(2)').getByText('Completed', { exact: true })).toHaveCount(1);
});
