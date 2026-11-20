import { randomUUID } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig, devices } from '@playwright/test';

const baseURL = 'http://127.0.0.1:4173';
const databasePath = process.env.DORMFIX_PLAYWRIGHT_DB_PATH ?? join(tmpdir(), `dormfix-playwright-${randomUUID()}.db`);
const attachmentsDir = process.env.DORMFIX_PLAYWRIGHT_ATTACHMENTS_DIR ?? join(tmpdir(), `dormfix-playwright-attachments-${randomUUID()}`);

export default defineConfig({
  testDir: './tests/e2e',
  fullyParallel: false,
  forbidOnly: Boolean(process.env.CI),
  retries: 0,
  workers: 1,
  reporter: 'list',
  use: {
    baseURL,
    trace: 'retain-on-failure',
  },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 375, height: 812 },
      },
    },
  ],
  webServer: {
    command: 'dotnet run --no-launch-profile --project "src/DormFix.Api/DormFix.Api.csproj" --urls=http://127.0.0.1:4173',
    url: `${baseURL}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      DormFix__Testing__UseSqliteDatabase: 'true',
      Database__InitializeOnStartup: 'true',
      StudentAccounts__Enabled: 'false',
      ConnectionStrings__TestConnection: `Data Source=${databasePath}`,
      Storage__IncidentAttachmentsPath: attachmentsDir,
    },
  },
});
