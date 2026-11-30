import { randomBytes } from 'node:crypto';

export function getE2ePassword(): string {
  const password = process.env.DORMFIX_E2E_PASSWORD;
  if (!password) {
    throw new Error('DORMFIX_E2E_PASSWORD must be provided by the Playwright test runner.');
  }
  return password;
}

export function getE2eSePayWebhookKey(): string {
  const apiKey = process.env.DORMFIX_E2E_SEPAY_KEY;
  if (!apiKey) {
    throw new Error('DORMFIX_E2E_SEPAY_KEY must be provided by the Playwright test runner.');
  }
  return apiKey;
}

export function createEphemeralStrongPassword(): string {
  return `Tmp@${randomBytes(10).toString('base64url')}1aA!`;
}
