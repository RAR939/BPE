import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: '.',
  workers: 1,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  use: {
    baseURL: process.env.BPE_WEB_URL ?? 'http://127.0.0.1:5173',
    actionTimeout: 15_000,
    launchOptions: { executablePath: process.env.BPE_CHROMIUM_PATH },
    trace: 'retain-on-failure',
  },
});
