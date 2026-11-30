import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { getE2ePassword } from './e2e-config';

const validPngBase64 = 'iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGNQTX6tmvyaAUIBACWKBc28sHaMAAAAAElFTkSuQmCC';
const validPngBuffer = Buffer.from(validPngBase64, 'base64');
const defaultPassword = getE2ePassword();

test('ảnh sinh viên gửi hiển thị đầy đủ trên phiếu báo cáo của quản sinh và xem phóng to được', async ({ page }) => {
  await page.goto('/');
  await signIn(page, '20210001', defaultPassword);

  await expect(page.getByText('[Tap 1] Chọn loại sự cố (*)', { exact: true })).toBeVisible();
  await page.getByText('Nước', { exact: true }).filter({ visible: true }).click();
  await page.getByText('Sáng (08:00 - 11:30)', { exact: false }).filter({ visible: true }).click();

  await page.locator('#incidentPhotoInput').setInputFiles({
    name: 'voi-nuoc-ro-ri.png',
    mimeType: 'image/png',
    buffer: validPngBuffer,
  });
  await expect(page.locator('#photoCountLabel')).toHaveText('Đã chọn: 1 / 3 ảnh');

  const description = `Vòi nước bồn rửa rò rỉ E2E ${Date.now()}`;
  await page.getByPlaceholder('Mô tả cụ thể sự cố để thợ mang linh kiện phù hợp...').fill(description);

  const createResponsePromise = page.waitForResponse((response) =>
    response.request().method() === 'POST' && new URL(response.url()).pathname === '/api/incidents',
  );
  await page.getByRole('button', { name: /GỬI BÁO CÁO NGAY/ }).filter({ visible: true }).click();
  const createResponse = await createResponsePromise;
  expect(createResponse.status(), await createResponse.text()).toBe(201);
  const createdPayload = await createResponse.json();
  const createdTicketCode = createdPayload.data.ticketCode as string;
  const attachmentUrl = createdPayload.data.attachments?.[0]?.fileUrl as string;
  expect(attachmentUrl).toMatch(/^\/api\/incidents\/\d+\/attachments\/\d+$/);

  await expect(page.getByRole('heading', { name: 'DANH SÁCH BÁO CÁO CỦA TÔI' })).toBeVisible();
  const studentReportCard = page.locator('#mTicketListContainer .card', { hasText: createdTicketCode });
  await expect(studentReportCard).toBeVisible();
  const studentThumb = studentReportCard.locator('img[data-attachment-url]').first();
  await expect(studentThumb).toBeVisible();
  await expect
    .poll(async () => studentThumb.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth === 2 && img.naturalHeight === 2))
    .toBe(true);

  await page.locator('button[title="Đăng xuất tài khoản"], button[title="Đăng xuất khỏi hệ thống"]').filter({ visible: true }).first().click();
  await expect(page.getByRole('heading', { name: 'ĐĂNG NHẬP HỆ THỐNG' })).toBeVisible();

  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, 'QS001', defaultPassword);

  const wardenCard = page.locator('.k-card', { hasText: description });
  await expect(wardenCard).toBeVisible();
  await expect(wardenCard).toContainText('📷 1 ảnh');
  await wardenCard.getByRole('button', { name: 'Chi tiết' }).click();

  await expect(page.locator('#drawerOverlay')).toHaveClass(/active/);
  const drawerPhotos = page.locator('#drawerPhotosContainer');
  await expect(drawerPhotos).not.toContainText('/api/incidents/');
  await expect(drawerPhotos).not.toContainText('attachments/');

  const drawerImg = drawerPhotos.locator('img').first();
  await expect(drawerImg).toBeVisible();
  await expect
    .poll(async () => drawerImg.evaluate((img: HTMLImageElement) => ({
      src: img.src,
      complete: img.complete,
      width: img.naturalWidth,
      height: img.naturalHeight,
    })))
    .toEqual({
      src: expect.stringMatching(/^blob:/),
      complete: true,
      width: 2,
      height: 2,
    });

  await drawerImg.click();
  const lightbox = page.locator('#photoLightboxOverlay');
  await expect(lightbox).toHaveClass(/active/);
  const lightboxImg = lightbox.locator('#photoLightboxImg');
  await expect(lightboxImg).toBeVisible();
  await expect
    .poll(async () => lightboxImg.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth === 2 && img.naturalHeight === 2))
    .toBe(true);

  await page.keyboard.press('Escape');
  await expect(lightbox).not.toHaveClass(/active/);
});

test('phiếu không có ảnh hiển thị 0 ảnh và trạng thái trống rõ ràng ở drawer quản sinh', async ({ page, request }) => {
  const studentToken = await apiLogin(request, '20210001');
  const description = `Sự cố không đính kèm ảnh ${Date.now()}`;
  const createResponse = await request.post('/api/incidents', {
    headers: { Authorization: `Bearer ${studentToken}` },
    multipart: {
      categoryId: '1',
      description,
      preferredTimeSlot: 'Chiều (13:30 - 17:00)',
    },
  });
  expect(createResponse.status(), await createResponse.text()).toBe(201);

  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/');
  await signIn(page, 'QS001', defaultPassword);

  const wardenCard = page.locator('.k-card', { hasText: description });
  await expect(wardenCard).toBeVisible();
  await expect(wardenCard).toContainText('📷 0 ảnh');
  await wardenCard.getByRole('button', { name: 'Chi tiết' }).click();

  const drawerPhotos = page.locator('#drawerPhotosContainer');
  await expect(drawerPhotos).toContainText('Sinh viên không đính kèm ảnh hiện trường.');
  await expect(drawerPhotos.locator('img')).toHaveCount(0);
});

test('endpoint ảnh đính kèm chặn truy cập ẩn danh và sinh viên phòng khác', async ({ request }) => {
  const studentToken = await apiLogin(request, '20210001');
  const otherStudentToken = await apiLogin(request, '20224567');
  const wardenToken = await apiLogin(request, 'QS001');

  const createResponse = await request.post('/api/incidents', {
    headers: { Authorization: `Bearer ${studentToken}` },
    multipart: {
      categoryId: '1',
      description: `Kiểm tra phân quyền ảnh ${Date.now()}`,
      attachments: {
        name: 'private.png',
        mimeType: 'image/png',
        buffer: validPngBuffer,
      },
    },
  });
  expect(createResponse.status(), await createResponse.text()).toBe(201);
  const fileUrl = (await createResponse.json()).data.attachments[0].fileUrl as string;

  expect((await request.get(fileUrl)).status()).toBe(401);
  expect((await request.get(fileUrl, { headers: { Authorization: `Bearer ${otherStudentToken}` } })).status()).toBe(403);

  const wardenResponse = await request.get(fileUrl, { headers: { Authorization: `Bearer ${wardenToken}` } });
  expect(wardenResponse.status()).toBe(200);
  expect(wardenResponse.headers()['content-type']).toBe('image/png');
  expect(wardenResponse.headers()['x-content-type-options']).toBe('nosniff');
  expect(Buffer.compare(await wardenResponse.body(), validPngBuffer)).toBe(0);
});

async function signIn(page: Page, code: string, password: string): Promise<void> {
  await page.getByLabel('Tài khoản (MSSV hoặc Mã Quản sinh)').fill(code);
  await page.getByLabel('Mật khẩu').fill(password);
  await page.getByRole('button', { name: /ĐĂNG NHẬP VÀO HỆ THỐNG/ }).click();
}

async function apiLogin(request: APIRequestContext, studentCode: string): Promise<string> {
  const response = await request.post('/api/auth/login', {
    data: { studentCode, password: defaultPassword },
  });
  expect(response.status()).toBe(200);
  return (await response.json()).data.token as string;
}
