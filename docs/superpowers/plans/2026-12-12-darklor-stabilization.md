# DarkLor-Changer — Kế hoạch ổn định trước khi thử nghiệm trên thiết bị

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Mục tiêu** — Ngăn mất dữ liệu, phân biệt lệnh được nhận với kết quả đã kiểm chứng và có một bộ test mặc định an toàn cho nhóm phát triển.

**Kiến trúc** — Daemon công bố rõ chức năng chưa hỗ trợ. Host kiểm tra kết quả trước khi lưu tệp hay nối tiếp tác vụ. API và WinForms dùng chung kết quả từ Core.

**Nền tảng** — SM-G965N / star2lte, LineageOS 20, daemon C++, Windows .NET 10, xUnit, pytest.

**Căn cứ** — [Thiết kế §7](../specs/2026-12-11-darklor-changer-design.md), [kế hoạch ROM](2026-12-11-darklor-shared-and-rom.md), [kế hoạch host](2026-12-11-darklor-windows-host.md), [README](../../../README.md), [CHANGELOG](../../../CHANGELOG.md). Mốc đối chiếu `master@b9b12bd`, 12/12/2026.

## Quyết định đề xuất

Giữ trạng thái **alpha nội bộ**. Ưu tiên bảo vệ dữ liệu trước khi tăng số thiết bị. Chưa đủ bằng chứng để cam kết hoàn tất trong 20–30 giây. Mốc tiếp theo là bản thử nghiệm chỉ đọc trên một SM-G965N. Chưa đưa việc mở rộng model, can thiệp chứng thực hoặc che giấu thiết bị vào đợt này.

| Mốc theo thiết kế | Bằng chứng hiện có | Điều còn thiếu |
|---|---|---|
| M1 ROM và vòng đời thiết bị | Nhật ký 12/12 ghi nhận build, flash Odin, boot sau reset, RPC HMAC, ghi profile và reboot | Sau reboot thông số vẫn mặc định, `pushed: false`. Recovery xóa cache. Bản sửa FBE chưa được xác nhận trên máy. Chưa đạt MVP. |
| M2 tích hợp Android | Có mã và kiểm tra tĩnh. Daemon trả `audit=pending` | Chưa có báo cáo thực tế cho từng lớp. Bản ROM trong nhật ký chưa có GMS. Đánh dấu chưa kiểm chứng. |
| M3 Windows | Đã có Core, API, UI, Scrcpy và Tests. 44 test host cục bộ qua | Chưa xác nhận toàn bộ UI trên máy thật. Backup/restore phía daemon chưa hoàn chỉnh. |

`STATE.md` là ảnh chụp tiến độ triển khai 10 task ROM. Dùng ghi chú phần cứng ngày 12/12 để đánh giá khả năng sử dụng. Không suy ra tỷ lệ hoàn thành từ số task hay số test.

## Ràng buộc chung

- Chỉ chạy mock và kiểm tra tĩnh theo mặc định. Không tự flash, reset, wipe hoặc thao tác trên điện thoại trong CI.
- Giữ API localhost và cấu trúc phản hồi hiện có. Khi thay đổi nghĩa của thành công, ghi rõ trong CHANGELOG.
- Không lưu khóa, serial thật hoặc dữ liệu cá nhân vào fixture hay báo cáo. Mỗi task một commit riêng sau khi kiểm tra.
- Các ước lượng dưới đây tính theo ngày công của một người, chưa gồm thời gian chờ máy, build ROM hoặc sửa lỗi mới.

## Năm tình huống cần kiểm tra

1. Backup rỗng hoặc ngắt giữa chừng phải dừng cả chuỗi (T1).
2. Tệp trùng tên phải giữ nguyên bản tốt gần nhất (T1).
3. Test mặc định trên máy có ADB đang kết nối không được chạm thiết bị (T2).
4. Socket thay đổi quyền hoặc nhãn phải làm test thất bại (T3).
5. Mất kết nối, nhận ACK hoặc audit còn chờ không được hiển thị hoàn tất (T4).

## T1 · P0 · Chặn mất dữ liệu khi backup chưa sẵn sàng · 1–2 ngày

**Phạm vi** — `rom/vendor/darklor/daemon/src/rpc_protocol.cpp` dòng 562–572, `host/DarkLor.Core/Backup/BackupManager.cs`, `host/DarkLor.Core/Rpc/DarkLorRpcClient.cs`, `host/DarkLor.Api/DarkLorApiServer.cs` dòng 219–226.

**Hợp đồng** — Daemon hiện chỉ trả metadata và coi stream khác rỗng là đã restore. Host có thể đổi tên tệp tạm ngay khi nhận thành công. Đây là rủi ro suy ra từ mã, chưa tái hiện mất dữ liệu. Giữ chữ ký hiện tại, trả lỗi `BACKUP_UNAVAILABLE` hoặc `RESTORE_UNAVAILABLE` cho tới khi có kiểm chứng khôi phục.

- [ ] Thêm test vào `host/DarkLor.Tests/BackupDeviceTests.cs` và `DarkLorApiWiringTests.cs` với mock trả OK nhưng 0 byte, stream bị ngắt, tệp đã tồn tại và restore chỉ trả cờ. Kiểm tra `Assert.False(result.Success)`, không còn tệp tạm mới, hash bản cũ giữ nguyên và số lệnh thay đổi sau backup bằng 0.
- [ ] Chạy bộ host bên dưới, xác nhận ca trả OK giả thất bại trước khi sửa.
- [ ] Cho hai handler chưa triển khai trả lỗi rõ ràng. Host từ chối daemon cũ thiếu bằng chứng toàn vẹn, không ghi đè archive. Giữ nhánh dừng sớm ở API. Cập nhật mock thành công để phân biệt với daemon cũ.
- [ ] Chạy lại bộ host và test daemon trên môi trường build ROM. Xác nhận cả trường hợp `then_change=true` bị chặn. Commit `fix: block unverified backups and restores`.

## T2 · P0 · Tách test thiết bị khỏi bộ mặc định · 0,5–1 ngày

**Phạm vi** — `host/DarkLor.Tests/LiveChangeTest.cs`, `KvDumpTest.cs`, `DarkLor.Tests.csproj`. Tạo `host/DarkLor.DeviceTests/DarkLor.DeviceTests.csproj` ngoài solution mặc định.

- [ ] Dùng `dotnet test host/DarkLor.Tests --list-tests` để chứng minh hiện có `Change_AppliesCoherentProfile_AndReboots` và `DumpKv`. Chỉ liệt kê.
- [ ] Chuyển test phần cứng sang project riêng, bỏ giá trị thiết bị và đường dẫn cá nhân cố định. Mặc định bỏ qua khi chưa chọn rõ thiết bị thử nghiệm. Gỡ thao tác ghi dump khỏi suite, thay bằng kiểm tra định dạng trong bộ nhớ.
- [ ] Liệt kê lại, yêu cầu cả hai tên cũ biến mất. Chạy `dotnet test host/DarkLorChanger.sln` khi không có ADB hay tệp secret, yêu cầu 0 lỗi và không tạo dump. Commit `test: isolate hardware operations`.

## T3 · P1 · Khôi phục kiểm tra hợp đồng init · 0,5 ngày

**Phạm vi** — `rom/vendor/darklor/tests/test_sepolicy_and_init.py:24` và `rom/vendor/darklor/init/init.darklor.rc`.

- [ ] Tái hiện lỗi bằng bộ Python bên dưới. Test đòi `stream`, tệp hiện dùng `stream+listen`.
- [ ] Đối chiếu cấu hình với bản ROM đã boot. Nếu đúng, kiểm tra đủ dòng socket trong block service, gồm `stream+listen 0660 root shell u:object_r:darklord_socket:s0`. Tách kiểm tra socket khỏi kiểm tra thứ tự init. Không sửa runtime chỉ để test qua.
- [ ] Dùng bản sao chuỗi trong bộ nhớ đổi quyền thành 0666 và bỏ nhãn, yêu cầu cả hai bị từ chối. Chạy lại toàn bộ Python, yêu cầu 0 lỗi. Commit `test: verify init socket contract`.

## T4 · P1 · Thể hiện đúng trạng thái trên API và UI · 1–2 ngày

**Phạm vi** — `host/DarkLor.Core/Devices/DeviceBackend.cs`, `host/DarkLor.Api/DarkLorApiServer.cs:298`, `host/DarkLor.UI/Tabs/BackupRestoreTab.cs`. Thêm `host/DarkLor.Core/Devices/OperationOutcome.cs` với `enum OperationOutcome { Accepted, Unverified, Verified, Failed }`.

- [ ] Trong `host/DarkLor.Tests/DarkLorApiWiringTests.cs` và `UiWiringTests.cs`, mô phỏng nhận lệnh, mất kết nối, kết nối lại, audit pending, lỗi rõ ràng. Mong đợi lần lượt Accepted, Unverified, Unverified, Unverified, Failed. Chỉ bằng chứng đọc lại hợp lệ mới cho Verified.
- [ ] Chạy bộ host và xác nhận ca nhận lệnh đang trả OK. Đối chiếu `DarkLorRpcClient.cs:67–83` với `LiveChangeTest.cs:39` để phân biệt xác thực lại với kết quả nghiệp vụ.
- [ ] Ánh xạ trạng thái chung vào thông báo hiện có. UI hiển thị “Chưa xác minh” khi thiếu bằng chứng. Vô hiệu hóa chức năng chưa hỗ trợ. Không tự thử lại thao tác ghi sau timeout.
- [ ] Chạy lại host, yêu cầu mọi ca qua và mỗi yêu cầu ghi chỉ gửi một lần. Commit `fix: distinguish accepted from verified operations`.

## T5 · P1 · Nghiệm thu bản chỉ đọc · 1 ngày sau T1–T4

- [ ] Tạo `docs/validation/sm-g965n.md` với commit host, mã build ROM, ngày, điều kiện đầu, kết quả mong đợi, thực tế và đường dẫn log đã ẩn thông tin cá nhân. Khởi tạo từng ca là NOT RUN.
- [ ] Trên máy thử nghiệm, kiểm tra boot bình thường, mở UI, đọc STATUS, rút/cắm lại USB, xác thực lại và kiểm tra thông báo chức năng chưa hỗ trợ. Lặp 3 phiên độc lập. Dừng nếu rơi vào recovery hoặc phát sinh ghi dữ liệu ngoài dự kiến.
- [ ] Chỉ chấp nhận bản chỉ đọc khi 3/3 phiên qua và hai bộ test cục bộ không lỗi. Cập nhật `README.md`, `STATE.md`, `CHANGELOG.md` theo cùng bảng chứng cứ. Commit `docs: record read-only acceptance results`.

**Điều kiện mở lại chức năng ghi ở đợt sau** — Cần kế hoạch riêng kiểm thử backup và restore cùng thiết bị với dữ liệu mẫu, so sánh hash sau khôi phục, thử archive hỏng và ngắt kết nối. Cần xác nhận riêng khả năng boot và giải mã dữ liệu sau bảo trì. Ba phiên chỉ đọc không chứng minh được các điều kiện này.

## Lệnh tái hiện tại mốc đánh giá

Chạy từ gốc repo bằng PowerShell. Giữ bộ lọc host cho tới khi T2 hoàn tất.

```powershell
dotnet test host/DarkLor.Tests --no-restore --filter 'FullyQualifiedName!~LiveChangeTest&FullyQualifiedName!~KvDumpTest' --verbosity quiet
uv run --no-project --with pytest --with jsonschema python -B -m pytest -p no:cacheprovider shared/tests rom/tests rom/vendor/darklor/tests rom/vendor/darklor/audit-app/tests -q --tb=line
```

Kết quả 12/12/2026 với .NET SDK 10.0.405 là 44/44 host, 25/26 Python. Python hệ thống thiếu pytest nên dùng uv. CTest, build ROM và kiểm tra phần cứng chưa chạy trong lần đánh giá này. Trên môi trường đã build daemon, chạy `ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure` và kiểm tra số test được phát hiện lớn hơn 0.
