import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { apiURL, assertStatus, command, complete, getInstance, history, start, tasks } from './stand';

const fixture = new URL('../../demo/definitions/purchase-approval', import.meta.url);
const bpmnXml = readFileSync(new URL(fixture.href + '.bpmn'), 'utf8');
const { definitionKey, nodeSettings, transitionSettings } =
  JSON.parse(readFileSync(new URL(fixture.href + '.json'), 'utf8'));
const input = { amount: 12500, department: 'Engineering' };

test('закупка использует собственные правила входа и решения', async ({ request }) => {
  const versions = `${apiURL}/api/definitions/${definitionKey}/versions`;
  const publish = (settings: object) => request.post(versions, {
    headers: { 'X-User-Id': 'supervisor' },
    data: command({ bpmnXml, nodeSettings: settings, transitionSettings }),
  });
  const invalidDefinition = await publish({ ...nodeSettings, Start: { inputFields: { amount: 'money' } } });
  await assertStatus(invalidDefinition, 422);
  const published = await publish(nodeSettings);
  await assertStatus(published, 201);
  const { version } = await published.json();

  await assertStatus(await start(request, command({ definitionKey, version, input: { ...input, amount: '12500' } })), 400);

  for (const authorized of [true, false]) {
    const started = await start(request, command({ definitionKey, version, input }));
    await assertStatus(started, 201);
    const { id } = await started.json();
    const [review] = await tasks(request, 'supervisor', id);
    expect(review.nodeId).toBe('BudgetReview');

    await assertStatus(await complete(request, 'supervisor', review.id,
      command({ result: { approved: true } })), 400);
    expect(await tasks(request, 'supervisor', id)).toHaveLength(1);

    await assertStatus(await complete(request, 'supervisor', review.id,
      command({ result: { authorized, reason: 'Проверили бюджет' } })), 200);
    expect(await getInstance(request, id)).toMatchObject({
      status: 'Completed', outcome: authorized ? 'Authorized' : 'Declined',
    });
    expect((await history(request, id)).filter(entry => entry.kind === 'Completed')).toHaveLength(1);
  }
});

for (const width of [390, 320]) {
  test(`закупка проходит через браузер на ширине ${width}px`, async ({ page, request }) => {
    const published = await request.post(`${apiURL}/api/definitions/${definitionKey}/versions`, {
      headers: { 'X-User-Id': 'supervisor' },
      data: command({ bpmnXml, nodeSettings, transitionSettings }),
    });
    await assertStatus(published, 201);
    const { version } = await published.json();
    const fits = async () => expect.poll(() =>
      page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);

    await page.setViewportSize({ width, height: 800 });
    await page.goto('/');
    await page.getByLabel('Определение').selectOption(definitionKey);
    await page.getByRole('combobox', { name: /^Версия/ }).selectOption(String(version));
    await page.getByLabel('Сумма', { exact: true }).fill(String(input.amount));
    await page.getByLabel('Подразделение', { exact: true }).fill(input.department);
    await expect(page.getByLabel('Название заявки')).toHaveCount(0);
    await fits();
    await page.getByRole('button', { name: 'Запустить', exact: true }).click();
    await page.waitForURL(/\/instances\/[^/]+$/);
    const instanceURL = page.url();
    const id = instanceURL.split('/').at(-1)!;
    await expect(page.getByLabel('BPMN-схема экземпляра').locator('[data-element-id="BudgetReview"].bpe-active')).toBeVisible();
    await fits();

    await page.getByLabel('Демопользователь').selectOption('supervisor');
    await page.getByRole('link', { name: 'Задачи', exact: true }).click();
    const card = page.getByRole('article').filter({ hasText: `${id}:BudgetReview` });
    const authorized = width === 390;
    await card.getByLabel('Решение', { exact: true }).selectOption(String(authorized));
    await card.getByLabel('Причина', { exact: true }).fill('Бюджет проверен');
    await fits();
    await card.getByRole('button', { name: 'Завершить задачу' }).click();
    await expect(card).toHaveCount(0);

    await page.goto(instanceURL);
    await expect(page.getByTestId('instance-status')).toContainText('Completed');
    await expect(page.getByRole('definition').filter({ hasText: authorized ? /^Authorized$/ : /^Declined$/ })).toBeVisible();
    const instance = await getInstance(request, id);
    expect(instance.input).toEqual(input);
    expect(instance.results.BudgetReview).toEqual({ authorized, reason: 'Бюджет проверен' });
    const decisions = page.getByRole('region', { name: 'Решения по заявке' });
    await expect(decisions).toContainText(authorized ? 'Согласовано' : 'Отклонено');
    await expect(decisions).toContainText('Руководитель (supervisor)');
    await expect(decisions).toContainText('Бюджет проверен');
    const entries = await history(request, id);
    const review = entries.find(entry => entry.kind === 'TaskCompleted');
    await expect(decisions.locator('time')).toHaveAttribute('datetime', review?.at ?? 'missing');
    await fits();

    await page.goto('/editor');
    const toggle = page.getByRole('button', { name: 'Свойства элемента' });
    await expect(toggle).toBeVisible();
    const canvas = page.locator('.editor-canvas .djs-container');
    await expect.poll(async () => (await canvas.boundingBox())?.width ?? 0).toBeGreaterThan(width - 50);
    await expect(page.locator('#editor-properties')).toBeHidden();
    await toggle.click();
    await expect(page.locator('#editor-properties')).toBeVisible();
    await fits();
  });
}
