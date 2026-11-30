import { randomBytes, randomUUID } from 'node:crypto';
import { rm } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import { tmpdir } from 'node:os';
import { join, relative, resolve, sep } from 'node:path';

const temporaryRoot = resolve(tmpdir());
const databasePath = join(temporaryRoot, `dormfix-playwright-${randomUUID()}.db`);
const attachmentsDir = join(temporaryRoot, `dormfix-playwright-attachments-${randomUUID()}`);
const e2ePassword = process.env.DORMFIX_E2E_PASSWORD ?? `E2e@${randomBytes(12).toString('base64url')}1aA`;
const e2eSePayWebhookKey = process.env.DORMFIX_E2E_SEPAY_KEY ?? `e2e-sepay-${randomBytes(16).toString('hex')}`;
const pathFromTemporaryRoot = relative(temporaryRoot, resolve(databasePath));
const attachmentsFromTemporaryRoot = relative(temporaryRoot, resolve(attachmentsDir));
if (
  pathFromTemporaryRoot === '..'
  || pathFromTemporaryRoot.startsWith(`..${sep}`)
  || attachmentsFromTemporaryRoot === '..'
  || attachmentsFromTemporaryRoot.startsWith(`..${sep}`)
) {
  throw new Error('Refusing to create Playwright temporary storage outside the system temp directory.');
}

let exitCode = 1;
try {
  exitCode = await new Promise((resolveExitCode) => {
    const child = spawn(
      process.execPath,
      [resolve('node_modules/@playwright/test/cli.js'), 'test', ...process.argv.slice(2)],
      {
        env: {
          ...process.env,
          DORMFIX_PLAYWRIGHT_DB_PATH: databasePath,
          DORMFIX_PLAYWRIGHT_ATTACHMENTS_DIR: attachmentsDir,
          DORMFIX_E2E_PASSWORD: e2ePassword,
          DORMFIX_E2E_SEPAY_KEY: e2eSePayWebhookKey,
        },
        stdio: 'inherit',
        windowsHide: true,
      },
    );

    child.once('error', (error) => {
      console.error('Could not start Playwright:', error);
      resolveExitCode(1);
    });
    child.once('close', (code) => resolveExitCode(code ?? 1));
  });
} finally {
  const cleanupResults = await Promise.allSettled([
    ...['', '-shm', '-wal'].map((suffix) => rm(`${databasePath}${suffix}`, { force: true })),
    rm(attachmentsDir, { recursive: true, force: true }),
  ]);
  const cleanupError = cleanupResults.find((result) => result.status === 'rejected');
  if (cleanupError?.status === 'rejected') {
    console.error('Could not remove the temporary Playwright SQLite database:', cleanupError.reason);
    if (exitCode === 0) exitCode = 1;
  }
}

process.exitCode = exitCode;
