import { expect, test, type Page } from '@playwright/test';
import { randomBytes, randomUUID } from 'node:crypto';
import { DatabaseSync } from 'node:sqlite';
import { getE2ePassword } from './e2e-config';

const wardenPassword = getE2ePassword();

test('kanban 4 cột tách Chờ nghiệm thu, ẩn phiếu đã đóng quá 3 ngày đồng bộ với Bảng và KPI tháng', async ({ page }) => {
  const tag = Date.now();
  const fixedOldDesc = `Chờ nghiệm thu cũ 6 ngày ${tag}`;
  const closedRecentDesc = `Đã đóng mới 1 ngày ${tag}`;
  const closedOldDesc = `Đã đóng cũ 10 ngày ${tag}`;

  const now = Date.now();
  seedWardenIncident({
    studentCode: '20210001',
    buildingCode: 'A1',
    roomNumber: '101',
    description: fixedOldDesc,
    status: 3, // Fixed / Chờ nghiệm thu
    createdAt: new Date(now - 6 * 86400_000),
    updatedAt: new Date(now - 5 * 86400_000),
    fixedAt: new Date(now - 5 * 86400_000),
  });
  seedWardenIncident({
    studentCode: '20210001',
    buildingCode: 'A1',
    roomNumber: '101',
    description: closedRecentDesc,
    status: 4, // Closed
    createdAt: new Date(now - 2 * 86400_000),
    updatedAt: new Date(now - 1 * 86400_000),
    closedAt: new Date(now - 1 * 86400_000),
  });
  seedWardenIncident({
    studentCode: '20210001',
    buildingCode: 'A1',
    roomNumber: '101',
    description: closedOldDesc,
    status: 4, // Closed (> 3 days)
    createdAt: new Date(now - 12 * 86400_000),
    updatedAt: new Date(now - 10 * 86400_000),
    closedAt: new Date(now - 10 * 86400_000),
  });

  await page.setViewportSize({ width: 1366, height: 850 });
  await page.goto('/');
  await signInWarden(page);

  await expect(page.locator('#colPendingCol')).toBeVisible();
  await expect(page.locator('#colProcessingCol')).toBeVisible();
  await expect(page.locator('#colReviewCol')).toBeVisible();
  await expect(page.locator('#colClosedCol')).toBeVisible();

  await expect(page.locator('#colReviewCards')).toContainText(fixedOldDesc);
  await expect(page.locator('#colClosedCards')).toContainText(closedRecentDesc);
  await expect(page.locator('#colClosedCards')).not.toContainText(closedOldDesc);

  await expect(page.locator('#kpiResolvedMonthPill')).toContainText(/^Tháng \d{2}\/\d{4}$/);
  await expect(page.locator('#btnHistoryArchivedCount')).toBeVisible();

  // Table view stays synced with 3-day active window
  await page.locator('#btnViewTable').click();
  await expect(page.locator('#tableBody')).toContainText(fixedOldDesc);
  await expect(page.locator('#tableBody')).toContainText(closedRecentDesc);
  await expect(page.locator('#tableBody')).not.toContainText(closedOldDesc);
  await page.locator('#btnViewKanban').click();

  // Mobile 4-tab bar switches columns cleanly
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.locator('#wMobTabReview')).toBeVisible();
  await expect(page.locator('#wMobTabClosed')).toBeVisible();
  await page.locator('#wMobTabReview').click();
  await expect(page.locator('#colReviewCol')).toHaveClass(/mobile-active/);
  await page.locator('#wMobTabClosed').click();
  await expect(page.locator('#colClosedCol')).toHaveClass(/mobile-active/);
});

test('thu gọn thanh tác vụ trái về 64px lưu qua reload và căn khít workspace Sơ đồ & Lịch sử', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 850 });
  await page.goto('/');
  await signInWarden(page);

  const rail = page.locator('.df-warden-rail');
  await expect(rail).toBeVisible();
  const initialBox = await rail.boundingBox();
  expect(initialBox?.width).toBeGreaterThan(220);

  await page.locator('#btnToggleWardenRail').click();
  await expect(page.locator('body')).toHaveClass(/df-rail-collapsed/);
  await expect
    .poll(async () => Math.round((await rail.boundingBox())?.width ?? 0))
    .toBe(64);

  // Verify Residency and History workspaces dock cleanly to left: 64px
  await page.locator('#railBtnResidency').click();
  await expect(page.locator('#residencyManagerModal')).toHaveClass(/active/);
  await expect
    .poll(async () => Math.round((await page.locator('#residencyManagerModal').boundingBox())?.x ?? -1))
    .toBe(64);

  await page.locator('#railBtnHistory').click();
  await expect(page.locator('#incidentHistoryModal')).toHaveClass(/active/);
  await expect(page.locator('#residencyManagerModal')).not.toHaveClass(/active/);
  await expect
    .poll(async () => Math.round((await page.locator('#incidentHistoryModal').boundingBox())?.x ?? -1))
    .toBe(64);

  // Reload preserves 64px collapsed state in localStorage
  await page.reload();
  await expect(page.locator('body')).toHaveClass(/df-rail-collapsed/);
});

test('workspace Lịch sử sự cố mở từ cột Đã đóng, lọc theo Tòa + Số phòng + Tháng/Năm, xem chi tiết và Esc đúng thứ tự', async ({ page }) => {
  const tag = Date.now();
  const targetCloseDate = new Date(Date.UTC(2026, 7, 15, 5, 0, 0)); // 15/08/2026 12:00 VN
  const a1TargetDesc = `Lịch sử A1 phòng 101 tháng 8 ${tag}`;
  const a2TargetDesc = `Lịch sử A2 phòng 101 tháng 8 ${tag}`;

  seedWardenIncident({
    studentCode: '20210001',
    buildingCode: 'A1',
    roomNumber: '101',
    description: a1TargetDesc,
    status: 4,
    createdAt: new Date(targetCloseDate.getTime() - 86400_000),
    updatedAt: targetCloseDate,
    closedAt: targetCloseDate,
  });
  seedWardenIncident({
    studentCode: '20210001',
    buildingCode: 'A2',
    roomNumber: '101',
    description: a2TargetDesc,
    status: 4,
    createdAt: new Date(targetCloseDate.getTime() - 86400_000),
    updatedAt: targetCloseDate,
    closedAt: targetCloseDate,
  });

  await page.setViewportSize({ width: 1366, height: 850 });
  await page.goto('/');
  await signInWarden(page);

  await page.locator('#btnOpenAllHistory').click();
  await expect(page.locator('#incidentHistoryModal')).toHaveClass(/active/);

  await page.locator('#historyYearSelect').selectOption('2026');
  await page.locator('#historyMonthSelect').selectOption('8');
  await expect(page.locator('#historyTableBody')).toContainText(a1TargetDesc);
  await expect(page.locator('#historyTableBody')).toContainText(a2TargetDesc);

  // Filter by Building A2 + Room 101
  await page.locator('[data-history-building="A2"]').click();
  await page.locator('#historyRoomInput').fill('101');
  await expect(page.locator('#historyTableBody')).toContainText(a2TargetDesc);
  await expect(page.locator('#historyTableBody')).not.toContainText(a1TargetDesc);

  // Click historical ticket row -> Detail drawer opens cleanly above History modal
  const row = page.locator('#historyTableBody tr', { hasText: a2TargetDesc });
  await row.click();
  await expect(page.locator('#drawerOverlay')).toHaveClass(/active/);
  await expect(page.locator('#drawerDesc')).toContainText(a2TargetDesc);

  // First Escape closes drawer only; History modal remains open
  await page.keyboard.press('Escape');
  await expect(page.locator('#drawerOverlay')).not.toHaveClass(/active/);
  await expect(page.locator('#incidentHistoryModal')).toHaveClass(/active/);

  // Second Escape closes History modal and returns to Kanban
  await page.keyboard.press('Escape');
  await expect(page.locator('#incidentHistoryModal')).not.toHaveClass(/active/);
  await expect(page.locator('#kanbanBoard')).toBeVisible();
});

test('tab phụ xem Nội quy KTX và PCCC hoạt động ở cả cổng Sinh viên lẫn Quản sinh', async ({ page }) => {
  // 1) Student mobile view -> tap bottom tab "Nội quy"
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/');
  await page.locator('#loginMssv').fill('20210001');
  await page.locator('#loginPassword').fill(wardenPassword);
  await page.getByRole('button', { name: /ĐĂNG NHẬP VÀO HỆ THỐNG/ }).click();
  await expect(page.locator('#tabNavRules')).toBeVisible();

  await page.locator('#tabNavRules').click();
  await expect(page.locator('#screenRules')).toHaveClass(/active/);
  await expect(page.locator('#studentRulesMount')).toContainText('NỘI QUY KÝ TÚC XÁ');
  await expect(page.locator('#studentRulesMount')).toContainText('679/QĐ-CNTT&TT');
  await expect(page.locator('#studentRulesMount')).toContainText('Điều 10');

  // Switch to PCCC tab and filter by keyword
  await page.locator('#studentRulesMount [data-rules-tab="pccc"]').click();
  await expect(page.locator('#studentRulesMount')).toContainText('NỘI QUY PHÒNG CHÁY CHỮA CHÁY');
  await expect(page.locator('#studentRulesMount')).toContainText('114');
  await expect(page.locator('#studentRulesMount')).toContainText('5 ĐIỀU KHÔNG');
  await page.locator('#studentRulesSearchInput').fill('cầu chì');
  await expect(page.locator('#studentRulesMount .df-rule-card')).toHaveCount(1);
  await expect(page.locator('#studentRulesMount')).toContainText('ĐIỀU III');

  // Logout student and verify Warden docked Rules workspace (with 64px collapsed rail)
  await page.locator('button[title="Đăng xuất khỏi hệ thống"], button[title="Đăng xuất tài khoản"]').filter({ visible: true }).first().click();
  await page.setViewportSize({ width: 1366, height: 850 });
  await signInWarden(page);

  await page.locator('#btnToggleWardenRail').click();
  await expect(page.locator('body')).toHaveClass(/df-rail-collapsed/);
  await page.locator('#railBtnRules').click();
  await expect(page.locator('#dormRulesModal')).toHaveClass(/active/);
  await expect
    .poll(async () => Math.round((await page.locator('#dormRulesModal').boundingBox())?.x ?? -1))
    .toBe(64);
  await expect(page.locator('#wardenRulesMount')).toContainText('NỘI QUY KÝ TÚC XÁ');

  await page.locator('#wardenRulesMount [data-rules-tab="pccc"]').click();
  await expect(page.locator('#wardenRulesMount')).toContainText('ĐIỀU VIII');

  await page.keyboard.press('Escape');
  await expect(page.locator('#dormRulesModal')).not.toHaveClass(/active/);
  await expect(page.locator('#kanbanBoard')).toBeVisible();
});

async function signInWarden(page: Page): Promise<void> {
  await page.locator('#loginMssv').fill('QS001');
  await page.locator('#loginPassword').fill(wardenPassword);
  await page.getByRole('button', { name: /ĐĂNG NHẬP VÀO HỆ THỐNG/ }).click();
  await expect(page.locator('#kanbanBoard')).toBeVisible();
}

function formatSqliteUtc(date: Date): string {
  return date.toISOString().replace('T', ' ').replace('Z', '');
}

function seedWardenIncident(input: {
  studentCode: string;
  buildingCode: string;
  roomNumber: string;
  description: string;
  status: number;
  createdAt: Date;
  updatedAt: Date;
  fixedAt?: Date;
  closedAt?: Date;
}): number {
  const databasePath = process.env.DORMFIX_PLAYWRIGHT_DB_PATH;
  if (!databasePath) throw new Error('The isolated Playwright SQLite path was not configured.');

  const database = new DatabaseSync(databasePath);
  try {
    const reporter = database
      .prepare('SELECT Id AS id FROM users WHERE StudentCode = ?')
      .get(input.studentCode) as { id: number } | undefined;
    const room = database
      .prepare(`
        SELECT r.Id AS id
        FROM rooms AS r
        INNER JOIN buildings AS b ON b.Id = r.BuildingId
        WHERE b.Code = ? AND r.RoomNumber = ?
      `)
      .get(input.buildingCode, input.roomNumber) as { id: number } | undefined;
    const category = database
      .prepare('SELECT Id AS id FROM equipment_categories WHERE Name = ?')
      .get('Điện') as { id: number } | undefined;

    if (!reporter || !room || !category) {
      throw new Error(`Missing seeded fixture data for ${input.buildingCode}-${input.roomNumber}`);
    }

    const result = database
      .prepare(`
        INSERT INTO incident_reports (
          TicketCode, RoomId, ReporterId, CategoryId, Description, PreferredTimeSlot,
          AutoPriority, FinalPriority, Status, IsEmergency, RowVersion, CreatedAt, UpdatedAt, FixedAt, ClosedAt
        ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      `)
      .run(
        `E2E-UI-${randomUUID().slice(0, 8)}`,
        room.id,
        reporter.id,
        category.id,
        input.description,
        'Bất kỳ lúc nào',
        3,
        3,
        input.status,
        0,
        randomBytes(16),
        formatSqliteUtc(input.createdAt),
        formatSqliteUtc(input.updatedAt),
        input.fixedAt ? formatSqliteUtc(input.fixedAt) : null,
        input.closedAt ? formatSqliteUtc(input.closedAt) : null,
      );

    return Number(result.lastInsertRowid);
  } finally {
    database.close();
  }
}
