# ESP-Termi (EspRemoteFlash)

Nạp code và xem Serial Monitor của ESP32 **từ điện thoại**, PC làm trung gian.

```
Điện thoại  ⇄  WebSocket (WiFi, mã PIN)  ⇄  App khay trên PC  ⇄  USB/COM  ⇄  ESP32
```

- **Serial Monitor từ xa**: log ESP đẩy lên điện thoại, gửi lệnh ngược xuống ESP.
- **Nạp từ xa**: PC nhả cổng COM → `arduino-cli compile --upload` → mở lại cổng, log compile/nạp về điện thoại.
- **Sửa code trên điện thoại**: sketch nhiều file (`.ino` + `.h/.cpp`, cả `src/`), thêm/xoá/nhập file, "Lưu + Nạp".
- **Báo lỗi compile**: "Kiểm tra" (compile không nạp, không cần ESP) → dòng lỗi tô đỏ, chạm lỗi để nhảy tới đúng file/dòng/cột.
- **Editor cho màn nhỏ**: số dòng, tô màu C/C++, thanh phím `{ } ( ) ; " < > #…`, gợi ý snippet (`#in` → `#include <…>`,
  `if` → `if (…) { }`, `Serial.pr…`) và tự đóng ngoặc — bấm **space** để chọn gợi ý đang sáng. Ô soạn tắt Telex/VNI của bàn phím.
- **Board theo từng sketch**: chọn trên điện thoại (S3 4MB / S3 N16R8 / S3 Supermini / ESP32 / FQBN tự gõ), lưu thành
  `sketch.yaml` chuẩn arduino-cli (Arduino IDE 2 cũng đọc được).
- **Thư viện**: tìm + cài từ điện thoại (`arduino-cli lib`). Compile báo thiếu `xyz.h` → app gợi ý đúng thư viện, bấm "Cài".
- **Cổng COM + baud** chọn trên điện thoại (tên dễ hiểu từ Device Manager), PC nhớ cho lần sau.
- **Mã PIN 6 số** cho mọi kết nối không phải từ chính PC (sai 5 lần → khoá IP 60 giây).

## Thư mục

| | |
|---|---|
| `*.cs`, `web/index.html` | App khay Windows (.NET 8, WinForms + Kestrel) và trang web test |
| `android/` | App Android (Kotlin, Compose, OkHttp) — bản test, UI tối giản |
| `sketches/` | Sketch Arduino mà điện thoại nạp được (mỗi thư mục 1 sketch) |

## Chạy

Cần .NET 8 SDK và Arduino IDE 2 (dùng `arduino-cli` đi kèm, cùng core/thư viện với IDE).

```powershell
dotnet build -c Release
.\bin\Release\net8.0-windows\EspRemoteFlash.exe            # tự chọn cổng COM, web ở :8765
.\bin\Release\net8.0-windows\EspRemoteFlash.exe --port COM6 --fqbn esp32:esp32:esp32s3
```

Chuột phải icon khay: địa chỉ cho điện thoại, mã PIN, mở trang điều khiển.

App Android: mở `android/` bằng Android Studio, hoặc `cd android; .\gradlew assembleDebug`.

## Test

```powershell
EspRemoteFlash.exe --selftest                        # PIN, sketch nhiều file, serial, lệnh LED (cần ESP chạy Led456/MultiFileDemo)
EspRemoteFlash.exe --selftest-upload MultiFileDemo   # + nạp thật rồi chờ ESP chạy code mới
```

Thoát app khay trước khi chạy selftest (1 cổng COM chỉ 1 chương trình mở được).
