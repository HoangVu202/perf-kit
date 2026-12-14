# PerfKit Web

Bản web (chạy trên localhost) của PerfKit Desktop: cùng chức năng — thiết bị adb, pull và quản lý session, tạo report, so sánh,
memory snapshot, cài đặt, panel Claude — nhưng giao diện là trang web mở bằng trình duyệt. Không cần Node hay CDN; toàn bộ
giao diện nằm trong file chạy duy nhất.

## Chạy

```
perfkit-web [--port <số>] [--no-browser] [--perf-data <thư mục>]
```

- `--port <số>`: cổng nghe, mặc định **7720**. Nếu cổng bận, server tự lấy cổng trống kế tiếp.
- `--no-browser`: không tự mở trình duyệt (chỉ in link ra console).
- `--perf-data <thư mục>`: thư mục perf-data chỉ dùng cho lần chạy này (mặc định lấy từ Cài đặt); không bao giờ ghi vào file cài đặt.

Khi khởi động, app in một dòng dạng:

```
PerfKit Web: http://localhost:7720/?t=<token>
Nhấn Ctrl+C để tắt.
```

Mở link đó (trình duyệt tự mở nếu không dùng `--no-browser`). Đóng tab trình duyệt không tắt server; mở lại link là thấy
đúng trạng thái đang có. Nhấn **Ctrl+C** trong console để tắt.

Nút **Duyệt… / Chọn thư mục… / Chọn file…** mở hộp chọn của hệ điều hành (Windows: hộp chọn của Explorer; macOS: hộp
chọn của Finder qua `osascript`). Server mở hộp này trên chính máy đang chạy, vì trình duyệt không cho trang web biết đường
dẫn đầy đủ của file. Nếu không mở được (hệ điều hành khác, hoặc lỗi), trang tự dùng hộp duyệt thư mục của chính nó.

## Lần đầu trên macOS

File tải về bị macOS cách ly (quarantine) nên chưa chạy ngay được:

1. `chmod +x perfkit-web`
2. Chuột phải file → **Open** (rồi **Open** lần nữa ở hộp thoại), hoặc chạy `xattr -d com.apple.quarantine perfkit-web`.
3. Chạy `./perfkit-web` trong Terminal.

## Chỉ dùng trên máy local

- Server chỉ nghe `127.0.0.1` / `::1`, không truy cập được từ máy khác.
- Mỗi lần chạy sinh một token ngẫu nhiên; link có `?t=<token>` đặt cookie rồi chuyển hướng bỏ token khỏi URL. Request không có
  cookie bị từ chối (401). Header `Host` phải là `localhost` / `127.0.0.1` / `[::1]` đúng cổng.
- Muốn dùng lại sau khi tắt: chạy lại và mở link mới (token cũ không còn hiệu lực).

## Yêu cầu

Giống PerfKit Desktop: `adb` trong PATH (hoặc đặt trong Cài đặt), Unity 6000.0.66f2 nếu xuất memory snapshot, Claude Code nếu
dùng panel Claude.

## Build

Từ thư mục `Cli~`: `tools/publish-web.ps1` (Windows) hoặc `tools/publish-web.sh` (macOS/Linux). Kết quả nằm ở
`dist/<rid>/perfkit-web(.exe)` với `win-x64`, `osx-arm64`, `osx-x64`. Lưu ý: script xoá cả thư mục `dist/` trước khi build
(kể cả bản Desktop do `publish-desktop` tạo).

## Về app Avalonia

PerfKit Desktop (Avalonia) **vẫn còn** cho đến khi đối chiếu đầy đủ chức năng và được duyệt; xem bảng đối chiếu ở
`docs/feature/android/perf-test/2026-12-04-perfkit-web-ui-parity.md`.
