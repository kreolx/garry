import { defineConfig, devices } from '@playwright/test';
import path from 'node:path';

const e2eDir = __dirname;
const rootDir = path.resolve(e2eDir, '..');
const baseURL = process.env.E2E_BASE_URL ?? 'http://localhost:5173';
const serverURL = process.env.HOGSMEADE_SERVER_URL ?? 'http://localhost:8080';
const manageServers = process.env.E2E_MANAGE_SERVERS !== '0';

export default defineConfig({
  testDir: e2eDir,
  outputDir: path.join(e2eDir, 'artifacts', 'test-results'),
  globalSetup: path.join(e2eDir, 'global-setup.ts'),
  timeout: 120_000,
  expect: {
    timeout: 10_000,
  },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: [
    ['list'],
    ['html', { outputFolder: path.join(e2eDir, 'artifacts', 'report'), open: 'never' }],
    ['json', { outputFile: path.join(e2eDir, 'artifacts', 'results.json') }],
  ],
  use: {
    baseURL,
    locale: 'ru-RU',
    timezoneId: 'Europe/Moscow',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'off',
    actionTimeout: 10_000,
    launchOptions: {
      args: [
        '--disable-background-timer-throttling',
        '--disable-backgrounding-occluded-windows',
        '--disable-renderer-backgrounding',
      ],
    },
  },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1280, height: 800 },
      },
    },
  ],
  webServer: manageServers
    ? [
        {
          command: 'dotnet run --project server/Hogsmeade.Server -c Release',
          cwd: rootDir,
          url: `${serverURL}/health/ready`,
          reuseExistingServer: true,
          timeout: 120_000,
          env: {
            RateLimiting__Enabled: 'false',
          },
          stdout: 'pipe',
          stderr: 'pipe',
        },
        {
          command: 'npm run dev --workspace client',
          cwd: rootDir,
          url: baseURL,
          reuseExistingServer: true,
          timeout: 60_000,
          stdout: 'pipe',
          stderr: 'pipe',
        },
      ]
    : undefined,
});
