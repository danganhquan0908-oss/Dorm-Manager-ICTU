import { expect, test, type Page } from '@playwright/test';
import { getE2ePassword } from './e2e-config';

const studentCode = '20210001';
const validPassword = getE2ePassword();

test.beforeEach(async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'ĐĂNG NHẬP HỆ THỐNG' })).toBeVisible();
});

test('sinh viên đăng nhập hợp lệ và xem thông tin phòng ở', async ({ page }) => {
  await signIn(page, validPassword);

  await expect(page.getByText('[Tap 1] Chọn loại sự cố (*)', { exact: true })).toBeVisible();
  await expect(visibleText(page, studentCode).first()).toBeVisible();
  await expect(visibleText(page, 'Nguyễn Văn A').first()).toBeVisible();
  await expect(visibleText(page, 'Tòa A1 - P.101').first()).toBeVisible();
});

test('đăng nhập sai mật khẩu hiển thị lỗi và giữ nguyên màn hình', async ({ page }) => {
  await signIn(page, 'sai-mat-khau-e2e');

  await expect(page.getByText(/mật khẩu không chính xác|không hoạt động/i)).toBeVisible();
  await expect(page.getByRole('heading', { name: 'ĐĂNG NHẬP HỆ THỐNG' })).toBeVisible();
});

test('sinh viên gửi yêu cầu sửa chữa và thấy phiếu chờ tiếp nhận', async ({ page }) => {
  await signIn(page, validPassword);

  const category = page.getByText('Nước', { exact: true }).filter({ visible: true });
  await category.click();
  await page.getByText('Chiều (13:30 - 17:00)', { exact: false }).filter({ visible: true }).click();

  const description = `E2E leak ${Date.now()}`;
  await page.getByPlaceholder('Mô tả cụ thể sự cố để thợ mang linh kiện phù hợp...').fill(description);
  const createResponsePromise = page.waitForResponse((response) =>
    response.request().method() === 'POST' && new URL(response.url()).pathname === '/api/incidents',
  );
  await page.getByRole('button', { name: /GỬI BÁO CÁO NGAY/ }).filter({ visible: true }).click();
  const createResponse = await createResponsePromise;
  expect(createResponse.status(), await createResponse.text()).toBe(201);

  await expect(page.getByText(/Đã gửi báo cáo #.*thành công/).filter({ visible: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'DANH SÁCH BÁO CÁO CỦA TÔI' })).toBeVisible();

  await page.getByRole('button', { name: /Chờ tiếp nhận/ }).filter({ visible: true }).click();
  await expect(page.getByText(`💧 ${description}...`, { exact: true }).filter({ visible: true }).first()).toBeVisible();
  await expect(
    page.getByText('Hẹn thợ: Chiều (13:30 - 17:00)', { exact: false }).filter({ visible: true }).first(),
  ).toBeVisible();
});

async function signIn(page: Page, password: string): Promise<void> {
  await page.getByLabel('Tài khoản (MSSV hoặc Mã Quản sinh)').fill(studentCode);
  await page.getByLabel('Mật khẩu').fill(password);
  await page.getByRole('button', { name: /ĐĂNG NHẬP VÀO HỆ THỐNG/ }).click();
}

function visibleText(page: Page, text: string) {
  return page.getByText(text, { exact: true }).filter({ visible: true });
}
