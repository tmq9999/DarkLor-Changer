# T1 — Kế hoạch triển khai bảo vệ bản sao lưu DarkLor

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans or superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Mục tiêu** — Giữ nguyên bản sao lưu cũ khi ghi lỗi và chặn mọi thông báo thành công giả từ tính năng backup/restore chưa hoàn thiện.

**Kiến trúc** — Host từ chối thao tác trên thiết bị trước khi mở stream. Daemon độc lập từ chối client cũ. Ghi stream cục bộ tiếp tục hoạt động với tệp riêng cho mỗi lần ghi và không ghi đè.

**Nền tảng** — .NET 10 Windows, xUnit, WinForms, C++/CTest. Mốc `master@b9b12bd` ngày 12/12/2026.

**Căn cứ** — [T1 trong kế hoạch ổn định](2026-12-12-darklor-stabilization.md#t1--p0--chặn-mất-dữ-liệu-khi-backup-chưa-sẵn-sàng--12-ngày), [thiết kế](../specs/2026-12-11-darklor-changer-design.md), [kế hoạch host](2026-12-11-darklor-windows-host.md).

## Phạm vi và quyết định

Đây là bản sửa P0, chưa triển khai engine khôi phục. Ước tính 1–2 ngày công, đã tính trong T1 của kế hoạch tổng. Nếu cần chỉnh môi trường build C++ thì ghi riêng thời gian chờ.

| Luồng | Sau T1 |
|---|---|
| Ghi stream cục bộ qua `BackupAsync` | Cho phép tên mới và stream khác rỗng. Tên trùng trả `BACKUP_EXISTS`. |
| Backup thiết bị, gồm cả `then_change=true` | `BACKUP_UNAVAILABLE`, không tạo tệp và không thực hiện lệnh tiếp theo |
| Restore thiết bị hoặc `RestoreAsync` đang trả về ngay | `RESTORE_UNAVAILABLE`. Giữ lỗi riêng cho thư mục MiChanger cũ. |
| Danh sách archive, `/getlist`, trạng thái | Tiếp tục đọc được dữ liệu cũ. Tệp có mặt chưa chứng minh khôi phục được. |

**Ràng buộc** — Giữ chữ ký công khai, dạng `ApiResultDto` và mã lỗi tham số thiếu. Không thêm cờ bật lại bằng cấu hình. Không chạy ADB, wipe, flash hoặc test trên điện thoại. Test dùng thư mục tạm riêng và mock. Không đưa thông tin xác thực vào log.

## Năm rủi ro cần kiểm chứng

1. Lỗi đọc stream làm mất archive cũ cùng tên (A).
2. Hai tác vụ ghi đồng thời hoặc lỗi ghi metadata tạo cặp tệp sai (A).
3. Daemon cũ trả OK với 0 byte hoặc chỉ một cờ restore (B).
4. API tiếp tục đổi trạng thái sau backup thất bại, hoặc UI gây exception khi nhấn nút (B).
5. Host cũ vẫn gọi daemon mới, hoặc kiểm tra hỗ trợ làm thay đổi thứ tự xác thực (C).

## A · Bảo toàn tệp cục bộ · 3–5 giờ

**Tệp** — `host/DarkLor.Core/Backup/BackupManager.cs`, `host/DarkLor.Tests/BackupAndAuditTests.cs`.

**Hợp đồng** — Giữ `Task BackupAsync(string hwSerial, BackupOptions opts, CancellationToken ct)`. Tên là một thành phần tên tệp Windows hợp lệ. Không chấp nhận đường dẫn, tên rỗng, `.`, `..` hoặc tên kết thúc bằng dấu cách hay dấu chấm. Báo `INVALID_BACKUP_NAME` trước mọi thao tác ghi.

- [ ] Thêm `Backup_ExistingPairSurvivesFailure`. Gieo archive và metadata, gọi lại với cùng tên và `ThrowingStream`. So sánh từng tệp bằng `Assert.Equal(before, await File.ReadAllBytesAsync(path))`. Xác nhận cả hai tệp gốc còn nguyên khi thao tác bị từ chối.
- [ ] Thêm `Backup_EmptyOrCancelledLeavesNoOutput`, `Backup_RejectsInvalidName`, `Backup_ConcurrentSameNameHasOneWinner` và `Backup_MetadataCollisionPreservesExistingSidecar`. Kiểm tra stream rỗng trả `EMPTY_BACKUP`, hủy giữ lỗi cancellation, không còn tệp tạm của tác vụ. Hai writer phải có đúng một thành công, nội dung và trường `bytes` phải khớp cùng writer. Thử cả trường hợp chỉ có metadata cũ.
- [ ] Chạy H1 bên dưới trước khi sửa. Ghi nhận kiểm tra mất tệp hoặc ghi đè thất bại đúng nguyên nhân. Không dùng dữ liệu thật.
- [ ] Thay `File.Create(part)` tên cố định bằng hai tệp tạm duy nhất cùng thư mục, mở với `FileMode.CreateNew`. Giữ định dạng metadata `darklor-v1`. Truyền đường dẫn tạm và số byte vào hàm ghi metadata. Kiểm tra hủy trước khi công bố.
- [ ] Công bố metadata trước rồi archive bằng `File.Move(..., overwrite: false)`. Chỉ dọn tệp do lần gọi này tạo. Nếu bước thứ hai lỗi, dọn metadata vừa công bố của chính tác vụ đó. Không xóa archive đích trong `catch`. Khi phát hiện xung đột đích trả `IOException("BACKUP_EXISTS")`. Giữ nguyên lỗi I/O khác.
- [ ] Chạy H1 lại, kiểm tra tệp cũ theo byte, không có `.part` mới. Commit `fix: preserve existing local backup pairs`.

Giới hạn của A là hai lần đổi tên riêng biệt. Mất điện giữa hai bước có thể để lại metadata lẻ. Giữ nguyên tệp lẻ và báo xung đột để kiểm tra thủ công. Chưa cam kết giao dịch nguyên tử cho cả cặp.

## B · Khóa thao tác thiết bị ở host · 3–5 giờ

**Tệp** — `host/DarkLor.Core/Backup/BackupManager.cs`, `host/DarkLor.Core/Rpc/DarkLorRpcClient.cs`, `host/DarkLor.Api/DarkLorApiServer.cs`, `host/DarkLor.UI/Tabs/BackupRestoreTab.cs`, `host/DarkLor.UI/Localization/Strings.cs`. Test trong `host/DarkLor.Tests/`.

**Hợp đồng** — Các phương thức thiết bị trả task lỗi `InvalidOperationException` với mã trong bảng. Host không dựa vào phản hồi của daemon cũ. Chức năng kiểm tra byte của transport vẫn phải được test riêng.

- [ ] Trong `Harness/MockDarkLordServer.cs` thêm `ConcurrentQueue<string> Commands` ghi từng tên lệnh ngay khi giải mã. Không lưu payload vào hàng đợi. Trong `BackupDeviceTests.cs` thay kỳ vọng thành công bằng `Backup_DeviceUnavailableSendsNothing` và `Restore_DeviceUnavailableSendsNothing`. Test mock cả dữ liệu rỗng và khác rỗng. Kiểm tra `Assert.Empty(daemon.Commands)` và thư mục đích không đổi.
- [ ] Trong `DarkLorRpcClientTests.cs`, chuyển ca kiểm tra truyền byte hiện tại sang `RpcFraming.WriteAsync` và hàm đọc tương ứng trên stream bộ nhớ. Thêm test gọi trực tiếp hai API stream sau xác thực, kiểm tra không có lệnh backup/restore mới. Trong `BackupAndAuditTests.cs` thêm `Restore_OrdinaryFileCannotReportSuccess`, giữ test legacy.
- [ ] Trong `DarkLorApiWiringTests.cs` dùng `StartAsync(dir)` và mock. Đổi test backup thành công cũ thành kiểm tra lỗi. Gọi `/backuponly`, `/backup`, `/backup?serial=DEV1&then_change=true` và `/restore` với tham số hợp lệ và tệp mẫu đã có. Mỗi ca phải thỏa `Assert.False(dto.Success)`, đúng mã, `Assert.Empty(daemon.Commands)`, hash tệp cũ giữ nguyên. Kiểm tra riêng trường hợp thiếu serial, thiếu filename và đọc danh sách.
- [ ] Trong `UiWiringTests.cs`, đổi tên ca chỉ gọi `RefreshList()` cho đúng hành vi. Kiểm tra cả hai nút ghi bị vô hiệu hóa, danh sách vẫn chứa `seed.tar.zst`. Chạy H1 và xác nhận ca mới chưa đạt.
- [ ] Chặn sớm `BackupFromDeviceAsync`, `RestoreToDeviceAsync`, `BackupStreamAsync`, `RestoreStreamAsync` và nhánh trả thành công rỗng của `RestoreAsync`. Giữ lỗi định dạng legacy. Giữ nhánh thoát sớm `!result.Success` trong `BackupEndpoint`. Chuẩn hóa lỗi thiếu manager của restore thành `RESTORE_UNAVAILABLE` sau kiểm tra tham số.
- [ ] Vô hiệu hóa hai nút trên tab và thêm thông báo vi-VN/en-US giải thích chỉ có thể xem danh sách. Chạy H1 và H2, yêu cầu 0 lỗi. Commit `fix: stop unsupported device backup and restore before I/O`.

## C · Bảo vệ client cũ ở daemon · 2–4 giờ

**Tệp** — `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`, `rom/vendor/darklor/daemon/tests/test_rpc_auth.cpp`.

**Hợp đồng** — `RpcSession::Dispatch` tiếp tục kiểm tra xác thực trước khi xử lý lệnh. Client đã xác thực nhận `ok=false` kèm mã tương ứng, không có cờ reboot hay restore thành công.

- [ ] Thêm `TestBackupRestoreUnavailable` vào `main()` của test. Dùng phiên đã xác thực theo fixture HMAC hiện có. Kiểm tra cả hai lệnh, restore với stream rỗng và khác rỗng. Kiểm tra `!response.ok`, `response.error_code` và `response.data.empty()`. Phiên chưa xác thực phải nhận `ERR_UNAUTHORIZED`.
- [ ] Chạy C1, xác nhận daemon cũ còn báo thành công. Thay hai nhánh tại dòng 562–570 bằng `return Error(request, "BACKUP_UNAVAILABLE")` hoặc `return Error(request, "RESTORE_UNAVAILABLE")` tương ứng.
- [ ] Chạy C1 lại, yêu cầu `test_rpc_auth` có chạy và toàn bộ CTest qua. Commit `fix: reject unimplemented archive RPCs`.

Daemon hiện đọc frame trước khi dispatch. C bảo đảm từ chối thực thi, không bảo đảm client cũ chưa truyền byte qua kết nối.

## D · Nghiệm thu và phát hành nội bộ · 1–2 giờ

- [ ] Chạy H1, H2, C1 từ checkout chứa A–C. Ghi phiên bản, commit, số test và lỗi vào `STATE.md`. Không đánh dấu đạt nếu CTest chưa chạy. Lỗi pytest init đã biết thuộc T3.
- [ ] Sửa `README.md` và `CHANGELOG.md` để nêu rõ thay đổi tương thích, cách nhận biết mã lỗi, giới hạn ghi local và trạng thái chỉ đọc. Commit `docs: document archive safety limits`.
- [ ] Phân phối host trước daemon trong môi trường thử nghiệm. Chỉ xác nhận kết quả sau khi hai phía đều đạt test. Nếu cần hoàn tác, giữ giao diện ghi bị khóa và giữ nguyên thư mục backup. Không quay về cặp host/daemon cùng báo thành công giả.

## Lệnh kiểm thử

H1 và H2 chạy từ gốc repo bằng PowerShell. H1 tại mốc ban đầu có 11 test qua, gồm cả test cùng lớp có tên khớp bộ lọc. Số lượng sẽ thay đổi khi bổ sung test.

```powershell
# H1
dotnet test host/DarkLor.Tests --no-restore --filter 'FullyQualifiedName~Backup|FullyQualifiedName~Restore' --verbosity quiet
# H2
dotnet test host/DarkLor.Tests --no-restore --filter 'FullyQualifiedName!~LiveChangeTest&FullyQualifiedName!~KvDumpTest' --verbosity quiet
```

C1 chạy trên máy build C++ đã cấu hình cho daemon.

```bash
cmake --build rom/vendor/darklor/daemon/build
ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure --no-tests=error
```

**Điều kiện mở lại ở kế hoạch sau** — Cần archive hợp lệ, định danh thiết bị khớp, xác minh kích thước và SHA-256, phục hồi dữ liệu mẫu cùng máy, so sánh dữ liệu sau phục hồi và kiểm tra gián đoạn. Không dùng riêng ACK, số byte hay kết quả mock làm bằng chứng khôi phục.
