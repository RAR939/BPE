import { defineConfig } from '@playwright/test';

if (process.env.BPE_E2E_ISOLATED !== '1' ||
    !['BPE_API_URL', 'BPE_WEB_URL', 'BPE_DEMO_SERVICE_URL'].every(key => process.env[key])) {
  throw new Error('Use npm test to start an isolated stand. For an external isolated stand, set BPE_E2E_ISOLATED=1 and all three BPE URLs.');
}

export default defineConfig({
  testDir: '.',
  workers: 1,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  use: {
    baseURL: process.env.BPE_WEB_URL,
    actionTimeout: 15_000,
    launchOptions: { executablePath: process.env.BPE_CHROMIUM_PATH },
    trace: 'retain-on-failure',
  },
});
