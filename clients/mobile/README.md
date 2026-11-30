# DormFix KTX — Mobile App (Android & iOS)

Ứng dụng di động đóng gói từ giao diện **DormFix KTX** bằng **Capacitor**, dùng chung 100% tính năng Sinh viên & Quản sinh (Sự cố, SOS realtime SignalR, Điện nước VietQR, Gửi xe MPS, Thông báo vận hành).

## 1. Cấu hình địa chỉ Server Backend (đổi trong 1 dòng)

Mở tệp [`mobile.env.json`](./mobile.env.json):

```json
{
  "serverUrl": "https://your-dormfix-server.example.com"
}
```

- **Lúc đang phát triển (chưa deploy):** đặt link **Dev Tunnel** hoặc IP LAN của máy chủ phát triển (`http://192.168.x.x:5000`).
- **Lúc deploy thật:** đổi thành tên miền thật (VD: `https://ktx.truong.edu.vn`), chạy `npm run sync:android` rồi build lại APK/AAB.

> Lưu ý: App tự động đính kèm header `X-Tunnel-Skip-AntiPhishing-Page: true` khi gọi về `*.devtunnels.ms`, nên API và SignalR đi xuyên qua Visual Studio Dev Tunnels mượt mà.

## 2. Cập nhật giao diện mới từ `DormFix.Api/wwwroot`

Mỗi khi chỉnh sửa `src/DormFix.Api/wwwroot/index.html` hoặc CSS, chạy:

```powershell
cd "d:\Dorm Fix\clients\mobile"
npm run sync:android
```

## 3. Xuất file cài đặt Android (`.apk` / `.aab`)

### Cách A — Build trực tiếp trên máy (cần cài Android Studio + JDK 21)
```powershell
cd "d:\Dorm Fix\clients\mobile"
npm run android:open
```
Trong Android Studio:
- Chạy thử ngay trên điện thoại cắm cáp USB hoặc máy ảo: bấm nút **Run ▶**.
- Xuất file `.apk` cài đặt hoặc `.aab` đưa lên Google Play: chọn **Build → Generate Signed App Bundle / APK**.

### Cách B — Build file `.apk` tự động trên mây (không cần cài Android Studio trên máy)
1. Đẩy mã nguồn lên GitHub.
2. Vào tab **Actions → Build DormFix Android APK → Run workflow**, nhập URL server rồi bấm chạy.
3. Sau ~3 phút tải ngay tệp `DormFix-KTX-Android-APK` (`app-debug.apk`) về cài thẳng lên điện thoại Android.

### Cách C — Dùng ngay lập tức trên cả Android & iOS qua PWA (không cần build)
Mở link server backend của bạn (VD: `https://ktx.truong.edu.vn`) bằng Chrome (Android) hoặc Safari (iOS) → chọn **Cài đặt ứng dụng / Thêm vào Màn hình chính** để có ngay biểu tượng DormFix KTX chạy toàn màn hình.

## 4. Build cho iOS (cần máy Mac + Xcode)
```bash
cd clients/mobile
npm install @capacitor/ios
npx cap add ios
npm run sync
npm run ios:open
```
Trong Xcode: đăng ký URL Scheme `dormfix` (để Microsoft SSO quay lại app qua `dormfix://auth`), thêm quyền Camera/Photo Library trong `Info.plist`, rồi bấm **Archive**.
