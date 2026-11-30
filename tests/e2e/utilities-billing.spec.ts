import { expect, test, type Page } from '@playwright/test';
import { getE2ePassword, getE2eSePayWebhookKey } from './e2e-config';

const wardenCode = 'QS001';
const studentCode = '20210001';
const validPassword = getE2ePassword();
const webhookApiKey = getE2eSePayWebhookKey();
const ktxBankAccount = '101000888999';

async function signInUser(page: Page, code: string, password = validPassword): Promise<void> {
  await page.locator('#loginMssv').fill(code);
  await page.locator('#loginPassword').fill(password);
  await page.locator('#btnLoginSubmit').click();
}

test('US3: kéo thả bảng điện nước chuẩn KTX (không nhập tay giá/chỉ số), tiền kiểm tra, phát hành hàng loạt & gạch nợ realtime qua SePay', async ({ browser, request }) => {
  const wardenContext = await browser.newContext({ viewport: { width: 1366, height: 860 } });
  const studentContext = await browser.newContext({ viewport: { width: 390, height: 844 } });
  const wardenPage = await wardenContext.newPage();
  const studentPage = await studentContext.newPage();

  try {
    // 1. Warden opens "Điện nước & SePay" -> lands directly on Drag-and-Drop Import tab
    await wardenPage.goto('/');
    await signInUser(wardenPage, wardenCode);
    await expect(wardenPage.locator('#railBtnUtilities')).toBeVisible();
    await wardenPage.locator('#railBtnUtilities').click();
    await expect(wardenPage.locator('#utilityBillingModal')).toHaveClass(/active/);
    await expect(wardenPage.locator('#utilViewImport')).toHaveClass(/active/);
    await expect(wardenPage.locator('#utilImportDropzone')).toBeVisible();

    // 2. Upload official 14-column KTX utility sheet (Month 10/2026: A1-101 = 1,005,440 đ + A2-101 = 2,249,800 đ + non-student row "Dung")
    const ktxCsv = [
      'BẢNG TỔNG HỢP TIỀN ĐIỆN NƯỚC PHẢI THU KTX,,,,,,,,,,,,,',
      'THÁNG 10/2026,,,,,,,,,,,,,',
      'D,P,Tiền điện,,,,,Tiền nước,,,,,,Tổng phải thu',
      'D,P,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Giá 2380+VAT 8%,Tổng tiền điện,Chỉ số đầu,Chỉ số cuối,Số tiêu thụ,Tiêu thụ*11800*VAT 5%,DV thoát nước (Tiêu thu*1500đ*VAT 8%),Tổng tiền nước,Tổng phải thu',
      ',,1,2,3=2-1,4,5=4*3,6,7,8=7-6,9,10,11,12=11+5',
      'A1,101,3264,3568,304,2570,781.280,190,206,16,198.240,25.920,224.160,1.005.440',
      'A2,101,30539,31180,641,2570,1.647.370,253,296,43,532.770,69.660,602.430,2.249.800',
      'A11,Dung,17152,17681,529,2570,1.359.530,4580,4609,29,359.310,46.980,406.290,1.765.820',
    ].join('\n');

    await wardenPage.locator('#utilImportFileInput').setInputFiles({
      name: 'Bang-Dien-Nuoc-KTX-10-2026.csv',
      mimeType: 'text/csv',
      buffer: Buffer.from(ktxCsv, 'utf-8'),
    });

    // Auto-preview extracts period 10/2026, unit prices (2,570 & 14,010), 2 valid rooms + 1 skipped non-student row
    await expect(wardenPage.locator('#utilImportPreviewSection')).toBeVisible();
    await expect(wardenPage.locator('#utilImportDetectedPricingText')).toContainText('2,570');
    await expect(wardenPage.locator('#utilImportDetectedPricingText')).toContainText('14,010');
    await expect(wardenPage.getByTestId('import-ready-count')).toHaveText('2 phòng');
    await expect(wardenPage.locator('#utilImportPreviewTableBody')).toContainText('1.005.440 đ');
    await expect(wardenPage.locator('#utilImportPreviewTableBody')).toContainText('Bỏ qua (Ngoài KTX)');

    // 3. One-click Confirm Commit -> auto-approves tariff and issues both room bills immediately
    await wardenPage.locator('#utilImportDueDateInput').fill('2026-11-20');
    await wardenPage.locator('#btnCommitUtilityImport').click();

    // Automatically switches to Bills List showing newly issued invoices
    await expect(wardenPage.locator('#utilViewBills')).toHaveClass(/active/);
    const wardenBillsBody = wardenPage.locator('#wardenUtilityBillsTableBody');
    await expect(wardenBillsBody).toContainText('10/2026');
    await expect(wardenBillsBody).toContainText('Tòa A1 · P.101');
    await expect(wardenBillsBody).toContainText('1.005.440 đ');
    await expect(wardenBillsBody).toContainText('Phong A1 101 chuyen tien dien nuoc');

    // Warden can still edit DueDate inline before payment
    const dueInput = wardenBillsBody.locator('tr', { hasText: 'Tòa A1 · P.101' }).locator('input[type="date"]').first();
    await dueInput.fill('2026-11-25');
    await wardenBillsBody.locator('tr', { hasText: 'Tòa A1 · P.101' }).getByRole('button', { name: 'Lưu' }).click();
    await expect(wardenPage.locator('#toastContainer')).toContainText(/hạn thanh toán/i);

    // 4. Student opens "Điện nước" on mobile -> sees 1,005,440 đ, drainage breakdown & VietQR Phong A1 101 chuyen tien dien nuoc
    await studentPage.goto('/');
    await signInUser(studentPage, studentCode);
    await studentPage.locator('#tabNavUtilities').click();

    const studentMount = studentPage.locator('#studentUtilityBillsMount');
    await expect(studentMount).toContainText('Hóa đơn Kỳ 10/2026');
    await expect(studentMount).toContainText('25/11/2026');
    await expect(studentMount).toContainText('198.240 đ');
    await expect(studentMount).toContainText('25.920 đ');
    await expect(studentMount.getByTestId('student-bill-total')).toHaveText('1.005.440 đ');
    await expect(studentMount.getByTestId('student-bill-qr-panel')).toBeVisible();
    await expect(studentMount.getByTestId('student-bill-account-number')).toHaveText(ktxBankAccount);
    await expect(studentMount.getByTestId('student-bill-sepay-memo')).toHaveText('Phong A1 101 chuyen tien dien nuoc');

    // 5. Mismatched SePay webhook -> routed to Warden Exceptions, bill stays UNPAID
    const mismatchRes = await request.post('/api/webhooks/sepay', {
      headers: { Authorization: `Apikey ${webhookApiKey}` },
      data: {
        id: 880001,
        gateway: 'Vietcombank',
        transactionDate: '2026-11-26 20:00:00',
        accountNumber: ktxBankAccount,
        transferType: 'in',
        transferAmount: 500000,
        referenceCode: 'VCB.E2E.MISMATCH.01',
        content: 'Phong A1 101 chuyen tien dien nuoc',
      },
    });
    expect(mismatchRes.status()).toBe(200);
    expect((await mismatchRes.json()).isException).toBe(true);
    await expect(studentMount.getByTestId('student-bill-qr-panel')).toBeVisible();

    await wardenPage.locator('#utilTabBtnExceptions').click();
    const excBody = wardenPage.locator('#paymentExceptionsTableBody');
    await expect(excBody).toContainText('VCB.E2E.MISMATCH.01');
    await excBody.locator('input[type="text"]').first().fill('Đối chiếu sao kê: sinh viên chuyển thiếu số tiền');
    await excBody.getByRole('button', { name: /Đã đối soát/ }).first().click();
    await expect(excBody).toContainText('✓ Đã đối soát');

    // Return to Bills tab
    await wardenPage.locator('#utilTabBtnBills').click();

    // 6. Exact SePay webhook (1,005,440 đ) -> settles in real time via SignalR, hides QR, displays receipt
    const validWebhookPayload = {
      id: 880002,
      gateway: 'Vietcombank',
      transactionDate: '2026-11-26 20:05:00',
      accountNumber: ktxBankAccount,
      transferType: 'in',
      transferAmount: 1005440,
      referenceCode: 'VCB.E2E.SETTLE.01',
      content: 'MBVCB.880002 Phong A1 101 chuyen tien dien nuoc',
    };
    const settleRes = await request.post('/api/webhooks/sepay', {
      headers: { Authorization: `Apikey ${webhookApiKey}` },
      data: validWebhookPayload,
    });
    expect(settleRes.status()).toBe(200);

    await expect(studentMount.getByTestId('student-bill-qr-panel')).toHaveCount(0);
    await expect(studentMount.getByTestId('student-bill-paid-receipt')).toBeVisible();
    await expect(studentMount.getByTestId('student-bill-paid-receipt')).toContainText('VCB.E2E.SETTLE.01');
    await expect(studentMount.getByTestId('student-bill-paid-by')).toHaveText('Không xác định');

    await expect(wardenBillsBody).toContainText('Đã thanh toán (PAID)');
    await expect(wardenBillsBody).toContainText('VCB.E2E.SETTLE.01');

    // 7. Duplicate webhook retry -> idempotent 200 OK
    const dupRes = await request.post('/api/webhooks/sepay', {
      headers: { Authorization: `Apikey ${webhookApiKey}` },
      data: validWebhookPayload,
    });
    expect(dupRes.status()).toBe(200);
    expect((await dupRes.json()).isDuplicate).toBe(true);
  } finally {
    await wardenContext.close();
    await studentContext.close();
  }
});
