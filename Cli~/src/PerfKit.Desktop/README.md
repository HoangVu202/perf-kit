# PerfKit Desktop

Ứng dụng desktop (Windows và macOS) cho dev Unity để đo và phân tích hiệu năng game Android: kéo dữ liệu PerfKit từ thiết bị, tạo báo cáo, kiểm tra (validate), so sánh hai phiên đo, xem memory snapshot và nhờ Claude phân tích kết quả.

## Ứng dụng làm gì

- Liệt kê thiết bị và kéo dữ liệu phiên đo từ máy qua adb.
- Tạo báo cáo (report.html, digest, analysis) từ một phiên đo, kèm phần memory khi có snapshot.
- Validate phiên đo: kiểm tra dữ liệu kéo về có đủ và đúng định dạng (meta, frames, snapshot).
- So sánh hai phiên đo, kiểm tra độ tương thích giữa chúng.
- Xuất và xem memory snapshot (leak, config finding).
- Panel Claude: nhờ Claude đọc kết quả và đề xuất hướng sửa (chỉ đọc, không sửa code).

## Yêu cầu

- **adb** (Android Platform Tools) có trong PATH, hoặc đặt đường dẫn trong Settings (`AdbPath`).
- **Unity 6000.0.66f2** để xuất memory snapshot (app chạy Unity batchmode trên project `SnapshotReader~`). Không cần Unity nếu không dùng snapshot.
- **Claude Code** cài bằng bộ cài native và đã đăng nhập (chỉ cần nếu dùng panel Claude):
  - Windows (PowerShell): `irm https://claude.ai/install.ps1 | iex`
  - macOS: `curl -fsSL https://claude.ai/install.sh | bash`
  - Sau khi cài, chạy `claude` một lần trong terminal để đăng nhập.

## Cấu hình lần đầu (Settings)

### GameRepos

Bảng ánh xạ `gameId` sang đường dẫn repo của game đó. Báo cáo và Claude dùng repo này để đọc code khi đưa ra gợi ý. Mỗi dòng gồm `GameId` (id game ghi trong phiên đo) và `Path` (thư mục gốc repo game trên máy bạn).

### ReaderProjectPath

Bản build đã publish nằm ngoài repo, nên app không tự tìm được project đọc snapshot. Để xuất memory snapshot, hãy đặt `ReaderProjectPath` trong Settings thành thư mục `Assets/PerfToolKit/SnapshotReader~` của repo game, ví dụ `D:\yarnAnd\Assets\PerfToolKit\SnapshotReader~`.

### Vị trí file settings

- Windows: `%APPDATA%\PerfKitDesktop\settings.json`
- macOS: `~/Library/Application Support/PerfKitDesktop/settings.json`

File này nằm trong thư mục cấu hình người dùng của hệ điều hành, không nằm trong repo.

## Tạo bản phân phối (publish)

Chạy từ thư mục `Assets/PerfToolKit/Cli~` (cần .NET 10 SDK). Cả hai script đều publish 3 bản self-contained, single-file là `win-x64`, `osx-arm64` và `osx-x64` vào `Cli~/dist/<rid>/`. Có thể chạy trên Windows, macOS hoặc Linux.

- Windows (PowerShell): `./tools/publish-desktop.ps1` (tuỳ chọn `-Version 1.0.0`)
- macOS / Linux: `./tools/publish-desktop.sh` (tuỳ chọn tham số version, ví dụ `./tools/publish-desktop.sh 1.0.0`)

Kết quả:

- `dist/win-x64/PerfKitDesktop.exe`
- `dist/osx-arm64/PerfKitDesktop.app` (Apple Silicon)
- `dist/osx-x64/PerfKitDesktop.app` (Intel)

Thư mục `dist/` đã nằm trong `.gitignore`. Hãy nén (zip) từng thư mục rồi gửi cho đồng đội.

## Chạy lần đầu trên macOS

Bản build không được ký (code signing) nên Gatekeeper sẽ chặn. Sau khi giải nén:

```sh
xattr -dr com.apple.quarantine PerfKitDesktop.app
```

Nếu file thực thi mất quyền chạy (thường xảy ra khi zip trên Windows), cấp lại:

```sh
chmod +x PerfKitDesktop.app/Contents/MacOS/PerfKitDesktop
```

Sau đó mở app bằng chuột phải, chọn Open, hoặc chạy `open PerfKitDesktop.app`.

> Có bản web mới chạy trên localhost cùng chức năng: xem [PerfKit Web](../PerfKit.Web/README.md).
