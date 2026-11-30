import { randomBytes, randomUUID } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig, devices } from '@playwright/test';

const baseURL = 'http://127.0.0.1:4173';
const databasePath = process.env.DORMFIX_PLAYWRIGHT_DB_PATH ?? join(tmpdir(), `dormfix-playwright-${randomUUID()}.db`);
const attachmentsDir = process.env.DORMFIX_PLAYWRIGHT_ATTACHMENTS_DIR ?? join(tmpdir(), `dormfix-playwright-attachments-${randomUUID()}`);
const e2ePassword = (process.env.DORMFIX_E2E_PASSWORD ??= `E2e@${randomBytes(12).toString('base64url')}1aA`);
const e2eSePayWebhookKey = (process.env.DORMFIX_E2E_SEPAY_KEY ??= `e2e-sepay-${randomBytes(16).toString('hex')}`);
const e2eJwtSecretKey = (process.env.Jwt__SecretKey ??= `e2e-jwt-${randomBytes(32).toString('hex')}`);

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
    command: 'dotnet run -c Release --no-launch-profile --project "src/DormFix.Api/DormFix.Api.csproj" --urls=http://127.0.0.1:4173',
    url: `${baseURL}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      Jwt__SecretKey: e2eJwtSecretKey,
      DormFix__Testing__UseSqliteDatabase: 'true',
      DormFix__Testing__SeedPassword: e2ePassword,
      Database__InitializeOnStartup: 'true',
      StudentAccounts__Enabled: 'false',
      ConnectionStrings__TestConnection: `Data Source=${databasePath}`,
      Storage__IncidentAttachmentsPath: attachmentsDir,
      SePay__WebhookApiKey: e2eSePayWebhookKey,
      SePay__KtxBankCode: 'VCB',
      SePay__KtxBankName: 'Vietcombank',
      SePay__KtxAccountNumber: '101000888999',
      SePay__KtxAccountHolderName: 'BAN QUAN LY KTX',
      SePay__MpsBankCode: 'MB',
      SePay__MpsBankName: 'MBBank',
      SePay__MpsAccountNumber: '202000555666',
      SePay__MpsAccountHolderName: 'NHA XE MPS',
    },
  },
});
