# S9+ Changer Info Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trên Galaxy S9+ SM-G965N, đổi profile một lần, giữ dữ liệu, chứng minh bản cấu hình đã nạp sau reboot và phục hồi đúng máy khi bị gián đoạn.

**Architecture:** WinForms và API tạo cùng một bản xem trước bất biến. Host giữ nhật ký theo máy, daemon kiểm tra revision và công bố một cặp cấu hình có thể phục hồi. Sau reboot, host đọc lại kết quả độc lập rồi hiển thị riêng từng máy.

**Tech Stack:** LineageOS 20 trên `star2lte`, .NET 10 WinForms, ASP.NET Core, xUnit, C++20, CMake/CTest, Soong, PowerShell 7 và Python chuẩn cho dữ liệu thử.

**Spec:** [Hợp đồng R1–R6 và căn cứ kiểm thử trên beta.1](../specs/2026-12-14-s9-changer-engine-design.md). Mốc nguồn `main@22ffc70`. Mọi ô dưới đây là việc dự kiến, chưa triển khai.

## Global Constraints

- Đích `SM-G965N / star2lte`, Windows `net10.0-windows`, daemon `C++20`, `CMake >= 3.22`, cả CMake và Soong. Giữ `ProfileMeta.SchemaVersion = 1` và `ProfileKvEncoder.MaxProfileKvBytes = 65536`.
- Mặc định `mode=none`, `ProxyAction.Keep`, `then_change=false`. Không chọn máy thì không ghi. Phạm vi bị từ chối phải dừng trước lần ghi đầu tiên.
- Không tự thử lại lệnh ghi. Đối soát chỉ đọc. Không nới SELinux, không dùng dữ liệu thật trong test tự động, không ghi bí mật, JSON/KV thô hoặc nội dung ứng dụng vào log.
- Tách `Accepted`, `Unverified`, `Verified`, `Failed` theo `OperationOutcome` hiện có. Bảo toàn dữ liệu ưu tiên hơn bật tính năng cho client cũ.

## Review Focus

1. Bỏ mọi dấu tick rồi quét lại, máy C thế chỗ A hoặc API có hai yêu cầu xen kẽ. Chặn mọi thao tác nhầm máy hay nhầm phạm vi ở T01–T02.
2. Mất điện sau đổi KV, JSON còn cũ hoặc cache mất. Đọc bản hợp lệ hoặc khóa ghi, không tự gửi lại ở T06–T09.
3. TCP kết nối lại vào cùng phiên boot, biên nhận cũ hoặc `STATUS` khớp nhưng tệp đã đổi. Không báo `Verified` ở T08–T09.
4. Metadata bị khóa, thiếu gói, `tar` trả 42, bản sao A đưa cho B hoặc tệp bị thay sau kiểm tra. Bản tốt vẫn nguyên và không ghi sai ở T04–T05, T10–T11.
5. PC đóng giữa chừng, A lỗi B đạt, người dùng hủy C hoặc lệnh cũ tới muộn. Một kết quả mỗi máy, chặn phát lại ở T07, T09 và T12.

---

## Lộ trình đề xuất

| Mốc | Phụ thuộc và mức ưu tiên | Sản phẩm kiểm được | Ước lượng |
|---|---|---|---:|
| A · Chặn lỗi beta.1 | T01 → T02 → T03 → T04 → T05, P0 | Bảy ca bổ sung được bao phủ, không tác dụng phụ sai, giữ bản cũ | 4–6 ngày công |
| B · Một máy giả lập | T06 → T07 → T08 → T09, P0 | Xem trước, một lần ghi, khôi phục tiến trình, có bằng chứng boot | 6–9 ngày công |
| C · Dữ liệu và lô | T10 → T11 → T12, P1 | Cấu hình có thể phục hồi, kết quả riêng từng máy | 5–8 ngày công |
| D · Nghiệm thu | T13 độc lập sau T05, T14 sau T11–T13 | Thử dữ liệu tự quản, hồ sơ chấp nhận riêng cho một máy và cho lô | 3–5 ngày công |

**Tổng dự kiến 18–28 ngày công** cho một kỹ sư quen repo, có sẵn máy build ROM. Chưa tính chờ máy, chờ dựng ROM hoặc xử lý lỗi phần cứng mới. Đánh giá lại sau T05 và T09. Trong hai ngày đầu tập trung T01–T02 và khóa Full/restore cũ. T03 và T05 có thể làm song song nếu tách người phụ trách. Không gộp nguyên nhánh `codex/t1-backup-safety` vì nhánh đó thay đường RPC đang sử dụng.

**Điểm dừng.** A có thể phát hành ở chế độ hạn chế ghi. B chỉ chạy mô phỏng. Sau T11 có thể chuẩn bị kiểm thử một máy. T14 quyết định riêng quyền ghi một máy và quyền chạy lô. T13 không tự mở Full. Danh mục props đã có kế hoạch riêng, không trộn vào các commit này.

### Phần nào thực sự cần build lại trên S9+

| Thay đổi | Nơi thực hiện | Cách chứng minh |
|---|---|---|
| Chọn đúng máy, xem trước, lịch sử, kiểm bản sao trên PC | Host Windows · T01–T04, T09, T12 | xUnit và hai daemon giả. Không cần dựng ROM để kiểm phần này. |
| Từ chối sai phạm vi, quản lý revision, công bố và phục hồi cặp KV/JSON | `darklord` · T01, T05–T07 | CTest cắt ngang từng bước và hai kết nối tranh cùng một máy. |
| Chứng minh boot và cấu hình đã nạp | `darklord --early-init` và `READBACK` · T08 | Soong, bản ROM thử đúng commit, đối chiếu sau mỗi boot. Daemon khởi động lại riêng phải giữ nguyên mã phiên. |
| Sao lưu và phục hồi chính xác hai tệp cấu hình | Cả hai đầu · T10–T11 | Dùng chung mẫu byte, thử A@7 → B@8 → A@9, sai máy bị chặn trước khi truyền. |

**Thứ tự dựng bản.** Trước tiên chạy CTest. Trên cây Android thử đã đồng bộ, dùng `source build/envsetup.sh`, `lunch lineage_star2lte-user` và `mka darklord` theo `rom/scripts/build_vps.sh`. T14 mới yêu cầu bản ROM thử tích hợp module cùng commit. Ghi lại commit, số build và SHA-256 của module nằm trong gói thử. Trường hợp chỉ build được module thì ghi “đã biên dịch”, chưa chấm đạt trên S9+. Không cần thay kernel hoặc giao diện Android để bắt đầu các việc này.

## Bản đồ tệp và trách nhiệm

Tất cả đường dẫn tính từ gốc repo. Trong từng việc, `Core`, `UI`, `API`, `Tests`, `Phone` là tiền tố chính xác dưới đây. Tên tệp mới được đánh dấu **tạo**. Tệp test mới đặt cạnh test đã có.

| Tiền tố | Thư mục | Chủ sở hữu và tệp chính |
|---|---|---|
| `Core` | `host/DarkLor.Core/` | `Profiles/ChangePolicy.cs`, `Profiles/ProfileRevision.cs`, `Devices/ChangeWorkflow.cs`, `Devices/OperationJournal.cs`, `Backup/SnapshotStore.cs` và `Backup/SnapshotReader.cs` quản lý luật chung. |
| `UI` | `host/DarkLor.UI/` | `Controls/DeviceFleetPanel.cs` chốt đích, `Tabs/DevicesChangeTab.cs` giữ preview và tiến độ, `Tabs/BackupRestoreTab.cs` hiển thị phạm vi. |
| `API` | `host/DarkLor.Api/` | `DarkLorApiServer.cs` nhận tham số và trả kết quả cùng nghĩa với UI. |
| `Tests` | `host/DarkLor.Tests/` | xUnit trên Windows, `Harness/MockDarkLordServer.cs` riêng cho từng máy. |
| `Phone` | `rom/vendor/darklor/daemon/` | `src/rpc_protocol.cpp` điều phối, `src/profile_transaction.cpp` công bố revision, `src/boot_receipt.cpp` lưu kết quả boot, `src/backup_stream.cpp` kiểm dữ liệu. |
| Hợp đồng | `shared/schema/` | `rpc-v1.md` mô tả phần mở rộng của khung hiện có, `snapshot-v2.schema.json` mô tả manifest mới. |

## Cách chạy các vòng kiểm thử

Dùng bản làm việc tách riêng khi bắt đầu triển khai. Giữ file đang làm dở của chủ repo. Ở mỗi bước RED phải thấy lỗi đúng khẳng định hoặc thiếu kiểu vừa thiết kế. Lỗi môi trường, test không chạy hay bộ lọc không tìm thấy test đều không tính. GREEN cần mã thoát 0, có test được chạy và không lỗi. Các lệnh viết gọn bên dưới dùng hai hàm sau từ gốc repo.

**Windows PowerShell 7** cho host. Tên truyền vào là lớp test hoặc tên phương thức.

```powershell
function Test-ChangerHost([string]$Case) {
    dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj -c Release --filter "FullyQualifiedName~$Case" --logger "console;verbosity=normal"
    if ($LASTEXITCODE -ne 0) { throw "Host test failed ($Case)" }
}
```

**Bash trên Linux tách biệt** cho native, không gắn thư mục dữ liệu điện thoại. Thêm từng `src/*.cpp` mới vào `Phone/CMakeLists.txt` và `Phone/Android.bp`. Tệp `tests/test_*.cpp` mới đăng ký bằng `add_darklor_test` chỉ trong CMake. Mỗi nhóm chạy cả build và CTest.

```bash
test_changer_phone() {
  cmake -S rom/vendor/darklor/daemon -B out/s9-ctest &&
  cmake --build out/s9-ctest -j 4 &&
  ctest --test-dir out/s9-ctest --no-tests=error --output-on-failure -R "^($1)$"
}
```

**Commit dự kiến.** Ở ô cuối từng việc, dùng `git add --` với đúng danh sách tệp của việc, kiểm `git diff --cached --check` và `git diff --cached --name-only`. Chỉ commit khi vùng stage đúng phạm vi. Không stage `out/`, dữ liệu thử sinh ra, tệp cấu hình thật hoặc tài liệu đang soạn của người khác.

**Quy tắc chuyển phiên bản.** Giữ test giao thức cũ trong fixture v1. Khi cổng ghi đã đóng, test sản phẩm cũ phải chứng minh bị từ chối trước tác dụng phụ. Giữ nguyên các khẳng định của luồng thành công trong fixture v2 và chạy lại từ T11. Không xóa test cũ để đạt số xanh. Dùng `git grep -n -E 'ChangeAndVerifyAsync|ApplyAndRebootAsync|RestoreToDevice|ChangeBatchAsync' -- host` để đối chiếu mọi nơi gọi trước mỗi thay đổi giao diện.

## A · Chặn lỗi có thể tác động tới dữ liệu

### T01 · Một ý định giữ dữ liệu từ UI tới daemon

**Tệp** · Tạo `Core/Profiles/ChangePolicy.cs` và `Tests/ChangePolicyTests.cs`. Sửa `Core/Devices/DeviceBackend.cs`, `Core/Backup/BackupManager.cs`, `Core/Models/RpcModels.cs`, `Core/Rpc/DarkLorRpcClient.cs`, `API/DarkLorApiServer.cs`, `UI/Tabs/DevicesChangeTab.cs`, `UI/Tabs/BackupRestoreTab.cs`, `Phone/src/rpc_protocol.cpp`. Test liên quan ở `Tests/DarkLorApiTests.cs`, `Tests/DarkLorApiWiringTests.cs`, `Tests/DarkLorRpcClientTests.cs`, `Tests/UxAndBackupPolishTests.cs`, `Phone/tests/test_wipe_and_tproxy.cpp`.

**Giao diện** · Nhận `WipeSpec` và `ProxyAction`. Tạo `ChangePolicy.Validate(WipeSpec request, ProxyAction proxy, bool factoryReset) : string?`, trả `null` nếu hợp lệ hoặc mã lỗi. `ChangePolicy.Preserve() : WipeSpec` tạo giá trị mới có mode `none`, danh sách rỗng và mọi cờ xóa tắt.

- [ ] Viết `NoBackend_ExplicitNoneMustStayNone` với `Assert.Equal("none", server.LastWipeMode)`. Thêm `InterleavedRequestsKeepScope` bằng hai yêu cầu xen kẽ, `Assert.Equal("none", a.LastWipeMode)` và `Assert.Equal(0, b.CountCommands("APPLY_AND_REBOOT"))` khi B có yêu cầu xung đột. Test cả trường thiếu, rỗng, lặp, sai, `factory_reset=true`, danh sách cũ trong UI, `none` kèm package tường minh và phản hồi `ERR_BAD_PAYLOAD`.
- [ ] RED · `Test-ChangerHost ChangePolicyTests` và `test_changer_phone test_wipe_and_tproxy`. Tái hiện `standard`, đường dự phòng ghi thêm hoặc chấp nhận danh sách xóa.
- [ ] Đặt mặc định an toàn ở model và parser. Đọc biến cục bộ trước `await`, giá trị `Last*` chỉ dành cho quan sát. Áp R1 cho UI/API/RPC. Xung đột trả `SCOPE_CONFLICT`, tổ hợp chưa hỗ trợ trả `SCOPE_UNAVAILABLE`. Tắt nút Factory, Full, restore cũ và `then_change=true` tới khi T11 đủ bằng chứng. Chặn tại backend cả khi gọi trực tiếp. Xóa nhánh biến lỗi payload thành nhiều lệnh ghi.
- [ ] Thêm kiểm tra ở daemon trước mọi ghi trong luồng Change. `WIPE_CLEAN` chỉ được báo đã lập kế hoạch. Không dùng `failed_actions > 0` làm thành công. Tạm khóa ghi của client chưa có hợp đồng T06. Điều chỉnh test cũ từng coi `none` kèm danh sách xóa là hợp lệ thành test từ chối ở biên RPC, giữ test riêng cho bộ lập kế hoạch.
- [ ] GREEN · Chạy lại hai lệnh RED và `Test-ChangerHost DarkLorApi`. Không có `SET_PROFILE`, lệnh xóa, gỡ hoặc reboot phát sinh từ yêu cầu bị từ chối.
- [ ] Commit `git commit -m "fix(change): preserve user data across UI API and RPC"`.

### T02 · Không chọn là không ghi

**Tệp** · Sửa `UI/Controls/DeviceFleetPanel.cs`, `UI/MainForm.cs`, `UI/Tabs/DevicesChangeTab.cs`, `UI/Tabs/BackupRestoreTab.cs`, `Core/Devices/DeviceManager.cs`. Tạo `Tests/TargetSelectionTests.cs`. Chỉnh fixture `Tests/UiWiringTests.cs`, `Tests/ZeroAdbTransportTests.cs` để chọn máy tường minh.

**Giao diện** · Dùng `DeviceManager.ScanEndpointsAsync(CancellationToken ct) : Task<IReadOnlyList<DeviceEndpoint>>`. Giữ `CheckedSerials : IReadOnlyList<string>`, thêm `DeviceFleetPanel.CaptureWriteTargets() : IReadOnlyList<string>` trả bản sao chỉ đọc. Restore đòi đúng một đích.

- [ ] Thêm test STA `UncheckedRowsMustNotBecomeBatchTargets` với `Assert.Empty(panel.CheckedSerials)`. `RefreshCannotRetarget` chốt A, đổi thứ tự, bỏ A, thêm C, kiểm `Assert.Equal(new[] { "A" }, frozen)` và `Assert.Empty(panel.CheckedSerials)`. Chạy thêm hai lượt quét hoàn tất ngược thứ tự, một lượt bị hủy và hai đường truyền cùng máy.
- [ ] RED · `Test-ChangerHost TargetSelectionTests` phải thấy `DEMO-A` bị tự chọn hoặc registry bị thay khi hủy.
- [ ] Bỏ mọi fallback chọn dòng đầu và tự tick khi refresh. Chỉ giữ giao của tập đã tick với máy đang kết nối. Đối chiếu bản chụp theo serial, không dùng chỉ số hàng. Với menu một máy, hiển thị đích rõ ràng và yêu cầu xác nhận độc lập. Hủy thì truyền `OperationCanceledException`, chỉ lượt quét mới nhất hoàn tất được thay registry.
- [ ] GREEN · `Test-ChangerHost TargetSelectionTests`, `Test-ChangerHost ZeroAdbTransportTests` và `Test-ChangerHost UiWiringTests`. Không máy mới nào tự nhận lệnh. Test UI cũ phải chọn đích rõ và dự kiến trạng thái bị khóa ở mốc A. Chạy lại các test luồng hợp lệ với mock hỗ trợ v2 từ T11.
- [ ] Commit `git commit -m "fix(fleet): require explicit targets and preserve scan state"`.

### T03 · Cấu hình hỏng vẫn vào được giao diện chỉ đọc

**Tệp** · Sửa `UI/Program.cs`, `UI/MainForm.cs`, `UI/DarkLor.UI.csproj`. Tạo `Tests/StartupSafetyTests.cs` và `tools/release/Test-ChangerPublish.ps1`.

**Giao diện** · Dùng `HostConfig.Load(string path, bool requireSecretForLiveDevice = false) : HostConfig`. Giữ `MainForm(HostServices? services = null, string? configPath = null)` để tương thích. Script nhận `-RepoRoot` và `-OutputRoot`, chỉ làm việc trên bản sao tạm mới.

- [ ] Viết `ReadOnlyFallbackMustSurviveBadJson` với `File.WriteAllText(path, "{")`, `Assert.Equal(3, form.TabCount)` và `Assert.Equal("{", File.ReadAllText(path))`. Test thêm JSON rỗng, thiếu secret, tệp không đọc được. Script publish đặt chuỗi đánh dấu giả trong bản sao nguồn, kiểm đầu ra không có chuỗi đó, `appsettings.local.json` hoặc khóa riêng.
- [ ] RED · `Test-ChangerHost StartupSafetyTests` và `pwsh -File tools/release/Test-ChangerPublish.ps1 -RepoRoot . -OutputRoot out/s9-publish-check` phải tái hiện lỗi JSON hoặc tệp cấu hình lọt sang đầu ra.
- [ ] Chỉ nạp cấu hình một lần tại startup. Nếu lỗi, truyền services rỗng và không đọc lại đường dẫn lỗi. Constructor gọi riêng phải cùng hành vi. Vô hiệu hóa kết nối và lệnh ghi, giữ nguyên tệp gốc. Publish vào đích mới, chỉ chép cấu hình mẫu, danh mục cần dùng và các tài nguyên được duyệt theo tên. Không chép cả thư mục vận hành.
- [ ] GREEN · Chạy lại hai lệnh RED, thấy 3 tab chỉ đọc và đầu ra sạch. Bảo đảm script kiểm bản làm việc sẽ phát hành, không chỉ xuất `HEAD` cũ.
- [ ] Commit `git commit -m "fix(host): keep invalid configuration read-only and out of releases"`.

### T04 · Bản sao cũ tồn tại nguyên vẹn dù bản mới lỗi

**Tệp** · Tạo `Core/Backup/SnapshotStore.cs` và `Tests/SnapshotStoreTests.cs`. Sửa `Core/Backup/BackupManager.cs`, `UI/Tabs/BackupRestoreTab.cs`, `API/DarkLorApiServer.cs`, `Tests/BackupDeviceTests.cs` và `Tests/BackupAndAuditTests.cs`.

**Giao diện** · Nhận `BackupOptions`, `DeviceBackupRequest` và `BackupStreamProof` hiện có. Tạo `SnapshotRef(Guid Id, string Label, string ArchivePath, string MetaPath)`, `SnapshotStore.PublishAsync(Guid id, string label, Stream source, string metadataJson, CancellationToken ct) : Task<SnapshotRef>` và `ListCommitted() : IReadOnlyList<SnapshotRef>`.

- [ ] Viết `ArchiveMustSurviveMetadataSharingViolation`. Với cùng nhãn, bản cũ chứa `[1,2,3]`, bản sau `[4,5,6]`, mô phỏng lỗi trước công bố. Kiểm `Assert.Equal(new byte[] {1,2,3}, File.ReadAllBytes(old.ArchivePath))`. Thêm hai writer cùng ID, hai ID cùng nhãn, hết đĩa, tên không hợp lệ và hủy ở từng bước. `MismatchedTargetMustStopBeforeRestore` kiểm `Assert.DoesNotContain("RESTORE_STREAM", fake.CommandHistory)` cho A → B.
- [ ] RED · `Test-ChangerHost SnapshotStoreTests` phải thấy ghi đè, sai máy hoặc thiếu kho bất biến.
- [ ] Ghi `.pending/<id>-<attempt>/profile.dlbk` và `meta.json` cùng ổ với `snapshots/<id>/`, kiểm lại hash, flush rồi `Directory.Move` khi đích chưa tồn tại. Thư mục tạm thuộc riêng từng lần thử kể cả khi tranh cùng ID, dùng hậu tố GUID ngẫu nhiên. Không dùng nhãn làm đường dẫn. Không dọn tệp của tác vụ khác. Bản v1 ở thư mục cũ chỉ được liệt kê riêng.
- [ ] Dùng chung kho cho luồng local và RPC. Cập nhật UI, danh sách API và đường đọc metadata cùng lần. Chặn bản sai máy, thiếu metadata hoặc định dạng chưa hỗ trợ trước RPC. Đổi `RestoreAsync` đang trả `Task.CompletedTask` thành lỗi rõ ràng khi không có đường phục hồi đã kiểm.
- [ ] GREEN · `Test-ChangerHost SnapshotStoreTests` và `Test-ChangerHost Backup`. Chỉ bản công bố đầy đủ xuất hiện, một writer thắng với cùng ID và không có bản cũ nào đổi byte.
- [ ] Commit `git commit -m "fix(backup): publish immutable snapshots and reject wrong targets"`.

### T05 · Lỗi nén và giải nén phải kết thúc tác vụ

**Tệp** · Sửa `Phone/include/darklor/backup_stream.h`, `Phone/src/backup_stream.cpp`, `Phone/src/rpc_protocol.cpp`, `Phone/tests/test_daemon_ops.cpp`, `Tests/DarkLorApiWiringTests.cs`. Dùng `Phone/include/darklor/process_exec.h` đang có.

**Giao diện** · Giữ `BackupStream::PackDirectory` và `BackupStream::RestoreDirectory` cho fixture cũ. Tạo `bool ValidateArchiveStep(bool requested, size_t expected, size_t actual, int exit_code, std::string* error)` trong namespace `darklor`. Cả nhánh pack và restore phải nhận mã thoát thật của runner.

- [ ] Thêm `TestRequiredArchiveStepFailsClosed` với `Check(!ValidateArchiveStep(true, 1, 1, 42, &error), "tar failed")` và `Check(!ValidateArchiveStep(true, 2, 1, 0, &error), "missing package")`. Trong `TestBackupAndRestoreFailClosed` thay kỳ vọng có thể bỏ qua gói bắt buộc. Dùng runner giả và thư mục giả để tái hiện cả hai đường trả 42, có ca đối chứng thành công. Kiểm `Assert.Equal(0, fake.CountCommands("APPLY_AND_REBOOT"))` khi backup thiếu.
- [ ] RED · `test_changer_phone test_daemon_ops` và `Test-ChangerHost DarkLorApiWiringTests`. Lỗi quan sát ban đầu là trả thành công dù mất thành phần hoặc giải nén thất bại.
- [ ] Tách phụ thuộc đọc danh sách gói, thư mục và runner thành tham số fixture. Chặn Full tại RPC khi không được hỗ trợ. Đường kiểm thử phải thật sự gọi runner giả, không đạt chỉ nhờ bị chặn sớm. Phân biệt `BACKUP_INCOMPLETE`, `ARCHIVE_PACK_FAILED`, `ARCHIVE_RESTORE_FAILED`. Không được thay dữ liệu đang dùng khi kiểm tra hoặc giải nén lỗi. Không dùng hash luồng làm bằng chứng restore.
- [ ] GREEN · Chạy lại hai lệnh RED. Đối chứng 3 mục đạt, lỗi 42 ở cả hai chiều đều trả lỗi. Tổng kết A bằng 5 ca host ở T01–T04 và 2 ca native, sau đó chạy toàn bộ hai bộ test.
- [ ] Commit `git commit -m "fix(daemon): reject partial archives and failed extraction"`.

## B · Đổi một profile trên một S9+ giả lập

### T06 · Hợp đồng phiên bản và bản xem trước cố định

**Tệp** · Tạo `Core/Profiles/ProfileRevision.cs`, `Core/Rpc/ChangerCapabilities.cs`, `Tests/ProfileRevisionTests.cs`. Sửa `Core/Rpc/DarkLorRpcClient.cs`, `Core/Models/ProfileV1.cs`, `UI/Tabs/DevicesChangeTab.cs`, `API/DarkLorApiServer.cs`, `Tests/Harness/MockDarkLordServer.cs`, `Phone/include/darklor/rpc_protocol.h`, `Phone/src/rpc_protocol.cpp`, `Phone/tests/test_daemon_ops.cpp`, `shared/schema/rpc-v1.md`.

**Giao diện** · Dùng `ProfileValidator.Validate(ProfileV1 profile, bool strictProvenance = false)` và `ProfileKvEncoder.Encode(ProfileV1 profile) : string`. Tạo `ChangerCapabilities.Parse(IReadOnlyDictionary<string,string> status) : ChangerCapabilities`, `ProfileRevision.FromPair(string kv, string json) : ProfileRevision` và `ChangePreview(Guid OpId, string TargetHash, Guid Epoch, long ExpectedRevision, string BeforeBoot, ProfileRevision Desired)`. `ProfileRevision` giữ chuỗi `Kv` và `Json` bất biến trong bộ nhớ, `ProfileId`, `KvHash` và `JsonHash`. Không in tự động các chuỗi này qua `ToString()`.

- [ ] Viết `PreviewBindsExactBytes` với `Assert.Equal(kv, preview.Desired.Kv)`, `Assert.Equal(64, preview.Desired.KvHash.Length)`. `RejectMixedPair` phải từ chối JSON hợp lệ khác nội dung dù có cùng ID, schema lạ, khóa trùng, KV 65537 byte và JSON thiếu. `OldDaemonIsReadOnly` kiểm `Assert.Equal(0, fake.CountCommands("APPLY_AND_REBOOT"))`. Test native thiếu epoch, revision âm, tràn số và client cũ.
- [ ] RED · `Test-ChangerHost ProfileRevisionTests` và `test_changer_phone test_daemon_ops`. Phải thiếu kiểu mới hoặc thiếu hợp đồng `STATUS`.
- [ ] Theo R2, mở rộng `STATUS`, chỉ quảng bá capability đã hoàn thành. Kiểm số thập phân không dấu âm trong khoảng `0..Int64.MaxValue`, từ chối tăng ở trần. Dùng `Guid` chuẩn dạng D, SHA-256 hex thường của byte UTF-8. Hai bên dùng chung một vector thử từ profile mẫu cố định. Nếu thiếu thông tin thì trả `UPGRADE_REQUIRED`. Dùng cùng quy tắc đọc nghiêm ngặt cho kho cũ theo R3.
- [ ] Hiển thị nhóm thay đổi, máy, revision, dữ liệu giữ lại và reboot. Chốt một lần sau bước tạo profile. Chỉnh đích, cấu hình hoặc revision làm mất xác nhận. Với API, thêm `POST /v2/change/preview` trả `op_id` và tóm tắt đã che dữ liệu. `POST /v2/change/confirm` nhận `op_id`, chỉ dùng preview trong bộ nhớ, một lần, hết hạn sau 5 phút. `GET /change` cũ vẫn kiểm tra đầu vào nhưng không tự ghi. Yêu cầu cũ muốn ghi trả `CONFIRMATION_REQUIRED`.
- [ ] Viết test `ExpiredAndRepeatedConfirm` với `Assert.Equal(1, confirmedCount)` khi xác nhận cùng preview hợp lệ hai lần và `Assert.Equal(0, expiredCount)` khi đã hết hạn. Đếm số lần gọi workflow giả để tránh đạt nhờ chức năng bị tắt. Tách trạng thái đã nhận và đã áp dụng trong mock. Chỉ cập nhật trạng thái sau điểm commit giả. Có thể ngắt kết nối trước hoặc sau điểm đó. Mỗi serial có một server riêng.
- [ ] GREEN · Chạy lại hai lệnh RED. Mock thiếu tính năng chỉ nhận truy vấn. Hai lần confirm tạo tối đa một lần gửi, preview đã hết hạn không gửi lệnh.
- [ ] Commit `git commit -m "feat(change): negotiate capabilities and freeze confirmed revisions"`.

### T07 · Daemon công bố cấu hình một lần và phục hồi được

**Tệp** · Tạo `Phone/include/darklor/profile_transaction.h`, `Phone/src/profile_transaction.cpp`, `Phone/tests/test_profile_transaction.cpp`. Sửa `Phone/src/atomic_io.cpp`, `Phone/src/rpc_protocol.cpp`, `Phone/src/main.cpp`, `Phone/CMakeLists.txt`, `Phone/Android.bp`, `Phone/tests/test_daemon_ops.cpp`. Đối chiếu chỉ đọc `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch` và `rom/vendor/darklor/init/init.darklor.rc`.

**Giao diện** · Dùng `RpcRequest` và `RpcResponse` hiện có. Tạo `ProfileTransaction(std::string cache_dir)` với `RpcResponse Apply(const RpcRequest& request)`, `RpcResponse Query(const RpcRequest& request) const`, `RpcResponse CloseUnreceived(const RpcRequest& request)` và `bool Recover(std::string* error)`. Đăng ký `OP_STATUS`, `CLOSE_UNRECEIVED` và hợp đồng mới trên `APPLY_AND_REBOOT`.

- [ ] Viết `CrashAtEachBoundary` cắt tiến trình con trước/sau từng lần đồng bộ và đổi tên, mở lại bằng instance mới. Kiểm `Check(old_pair || new_pair || blocked, "no mixed pair exposed")`. `DuplicateAndLateCommands` kiểm `Check(reboots == 1, "single reboot")`, revision chỉ tăng 1, replay khác nội dung bị chặn. Thêm hai phiên RPC tranh cùng máy, ổ đầy, KV mất, lỗi ghi JSON, ép lệnh cũ tới sau khi đóng yêu cầu chưa nhận.
- [ ] RED · `test_changer_phone 'test_profile_transaction|test_daemon_ops'`. Phải thấy thiếu giao dịch hoặc phục hồi cặp sai.
- [ ] Dùng khóa riêng của kho giữa các phiên, mã chủ tác vụ và trạng thái bền vững. Kiểm target, epoch, revision, ID, hash, `none`, dấu đã đóng và quyền sở hữu trước khi ghi. Đường sửa nóng, restore cũ và thay từng tệp phải dùng cùng khóa hoặc trả `UPGRADE_REQUIRED`. Một yêu cầu đã nhận không được kích hoạt reboot lần hai. Đọc trạng thái không được làm thay đổi phiên.
- [ ] Thực hiện trình tự R3. Chuẩn bị thư mục theo `op_id`, giữ cặp cũ, đồng bộ đủ dữ liệu, công bố KV, hoàn tất JSON và revision. Xử lý `NO_CHANGE` trước ghi. Nếu KV bằng nhau mà JSON khác thì trả `PAIR_AMBIGUOUS`. Phục hồi khi mở kho và trước bước nạp của DarkLor. Không để đọc cặp giữa quá trình. Không thay đường dẫn mà thành phần khởi động sớm đang đọc.
- [ ] `OP_STATUS` nhận `op_id` hoặc trả tác vụ dở gần nhất của đúng máy đã xác thực. `CLOSE_UNRECEIVED` chỉ do người vận hành yêu cầu theo R4, ghi dấu trước khi gỡ chặn. Hết cache tạo epoch mới, không nối lại tác vụ epoch cũ. Nếu không thể chứng minh trạng thái thì giữ `RECOVERY_REQUIRED`.
- [ ] GREEN · Chạy lại lệnh RED. Thử lặp `Recover` hai lần cho từng điểm cắt. Kết quả lần hai phải giữ nguyên revision, dữ liệu và số lần reboot.
- [ ] Commit `git commit -m "feat(daemon): recover interrupted profile transactions by revision"`.

### T08 · Chứng minh boot mới và đọc lại độc lập

**Tệp** · Tạo `Phone/include/darklor/boot_receipt.h`, `Phone/src/boot_receipt.cpp`, `Phone/tests/test_boot_receipt.cpp`, `Core/Devices/ChangeProof.cs`, `Tests/ChangeProofTests.cs`. Sửa `Phone/src/main.cpp`, `Phone/src/rpc_protocol.cpp`, `Phone/CMakeLists.txt`, `Phone/Android.bp`, `Core/Rpc/DarkLorRpcClient.cs`, `Core/Devices/DeviceBackend.cs`, `Tests/Harness/MockDarkLordServer.cs`, `Tests/AdbProcessTransportTests.cs`, `Tests/DarkLorApiWiringTests.cs`, `shared/schema/rpc-v1.md`.

**Giao diện** · Dùng `ChangePreview`, `KernelPushResult` và `OperationResult`. Tạo `bool RecordBootReceipt(const std::string& cache_dir, const KernelPushResult& result, std::string_view session)`, RPC `READBACK`, `GetReadbackAsync(CancellationToken ct) : Task<IReadOnlyDictionary<string,string>>` và `ChangeProof.Evaluate(ChangePreview expected, IReadOnlyDictionary<string,string> status, IReadOnlyDictionary<string,string> readback) : OperationResult`.

- [ ] Viết `ReconnectSameBootIsUnverified`, `StatusMatchesButFileChanged`, `OldReceiptCannotVerifyNewRevision` và `DirectAndAdbNeedSameProof`. Kiểm `Assert.Equal(OperationOutcome.Unverified, result.Outcome)`, `Assert.Equal(0, fake.CountCommands("EARLY_INIT"))`. Native `ReadbackIsPure` kiểm `Check(push_count == before, "read only")` và sửa tệp sau khi sinh biên nhận để thử phát hiện hash lệch.
- [ ] RED · `Test-ChangerHost ChangeProofTests` và `test_changer_phone test_boot_receipt`. Chứng minh trạng thái cũ hoặc bước kiểm có ghi lại từng được chấp nhận.
- [ ] Ở `--early-init`, dùng kết quả thật của bước nạp hiện có đúng một lần. Ghi biên nhận theo R4 gắn với phiên do hệ thống tạo một lần mỗi boot, độc lập với giá trị trong profile. Không tạo phiên mới ở khởi động daemon thường. Không cấp biên nhận tốt khi nạp lỗi. Chỉ quảng bá `profile_txn,readback_v1` khi triển khai đủ hai phần.
- [ ] Trả `target_hash,store_epoch,op_id,revision,kv_sha256,json_sha256,boot_session,boot_ready,loaded` từ lần đọc tệp và biên nhận, kèm mã lỗi nếu thiếu. Kết nối lại chỉ là điều kiện bắt đầu đọc. Dùng cùng tiêu chí cho USB-Direct, LAN, ADB. Nối lại trong hạn `bootTimeout`, truyền hủy, cấm gọi `EARLY_INIT` để sửa kết quả. So sánh theo R4, kể cả `NO_CHANGE`.
- [ ] GREEN · Chạy lại hai lệnh RED cùng `Test-ChangerHost AdbProcessTransportTests`. Chỉ đủ chứng cứ mới hiện “Cấu hình đã nạp”. Cùng phiên khi cần reboot, sai dữ liệu hoặc thiếu biên nhận đều chưa xác minh.
- [ ] Commit `git commit -m "feat(verify): compare requested reported and freshly read profile state"`.

### T09 · Nhật ký tác vụ và tiếp tục sau khi PC đóng

**Tệp** · Tạo `Core/Devices/OperationJournal.cs`, `Core/Devices/ChangeWorkflow.cs`, `Tests/OperationRecoveryTests.cs`. Sửa `Core/Devices/DeviceJobCoordinator.cs`, `Core/Devices/DeviceBackend.cs`, `Core/HostServices.cs`, `Core/Rpc/DarkLorRpcClient.cs`, `UI/MainForm.cs`, `UI/Tabs/DevicesChangeTab.cs`, `API/DarkLorApiServer.cs`, `Tests/CoordinatorAndProxyTests.cs`.

**Giao diện** · Tái dùng `TryRunWriteAsync(string hwSerial, string opName, Func<CancellationToken,Task<OperationResult>> work, CancellationToken ct)`. Tạo `OperationJournal.SaveAsync(OperationEntry entry, CancellationToken ct) : Task`, `LoadPending() : IReadOnlyList<OperationEntry>`, `ChangeWorkflow.RunAsync(string serial, ChangePreview preview, CancellationToken ct) : Task<OperationResult>`, `ReconcileAsync(string serial, OperationEntry entry, CancellationToken ct) : Task<OperationResult>`. `OperationEntry` chứa các trường tóm tắt R2, boot trước, mã snapshot, giai đoạn, thời điểm UTC, lỗi và kết quả. Không chứa `ProfileRevision` thô. Khi đối soát sau restart, dùng overload `ChangeProof.Evaluate(OperationEntry expected, IReadOnlyDictionary<string,string> status, IReadOnlyDictionary<string,string> readback)` để kiểm theo hash đã lưu.

- [ ] Test `RestartAtEveryPhaseNeverReplays` tạo lại `HostServices` từ cùng thư mục tạm sau mỗi bước. `Assert.Equal(1, fake.CountCommands("APPLY_AND_REBOOT"))` sau khi đã gửi, bằng 0 nếu hủy trước gửi. Thêm `DroppedAckAfterCommit`, `UnknownOpRequiresExplicitClose`, `CorruptJournalBlocksWrite`, `TwoHostsOneDevice` và kiểm log không chứa chuỗi đánh dấu bí mật.
- [ ] RED · `Test-ChangerHost OperationRecoveryTests`. Thiếu lịch sử hoặc gửi lặp khi tiến trình được tạo lại.
- [ ] Lưu riêng theo tài khoản Windows tại `LocalApplicationData/DarkLor/operations/<target_hash>/<op_id>.json`. Nhật ký thay tệp nguyên tử sau flush. Các bước là `Previewed → Prepared → Sending → AwaitBoot → Readback → Finished` hoặc `NeedsReview`. Lưu `Sending` trước lần gửi đầu tiên, nếu không thể lưu thì không gửi. Sau khi có thể đã gửi, hủy hoặc lỗi mạng chuyển `NeedsReview`. Dùng token riêng có thời hạn cho việc chốt nhật ký khi yêu cầu bị hủy.
- [ ] Chuẩn hóa khóa serial cho UI/API và gom các đường ghi liên quan về một coordinator trong `HostServices`. Chỉ lấy khóa một lần ở ngoài cùng. Đường con nhận client đã cấp, không gọi lại `ExecuteOutcomeAsync` đang lấy khóa. Giữ chữ ký công khai `ChangeAndVerifyAsync` để gọi workflow sau khi xác nhận. Khi chưa đủ bằng chứng, workflow chỉ dùng dữ liệu thử đã tách riêng. Đưa các lệnh tự động kèm theo ra khỏi giao dịch cấu hình.
- [ ] Mở lại app chỉ truy vấn `STATUS`, `OP_STATUS` và `READBACK`. Hiển thị “Kiểm tra lại”, “Đóng yêu cầu chưa nhận” theo R4, không thực thi thao tác thứ hai trong nền. Cho phép đối chiếu từ PC khác qua biên nhận thiết bị. Nếu mất cả bằng chứng mong đợi lẫn log, giữ `Unverified`. Chưa nối snapshot T11 thì chỉ cấp quyền chạy cho test có kho giả.
- [ ] GREEN · `Test-ChangerHost OperationRecoveryTests` và `Test-ChangerHost CoordinatorAndProxyTests`. Cùng một máy chỉ có một tác vụ ghi. Đóng rồi mở lại nhiều lần không làm tăng số lần ghi, không tự xóa lịch sử lỗi.
- [ ] Commit `git commit -m "feat(host): persist operations and reconcile without replay"`.

## C · Phục hồi cấu hình và vận hành nhiều máy

### T10 · Bản sao có thể kiểm chứng nội dung

**Tệp** · Tạo `shared/schema/snapshot-v2.schema.json`, `Core/Backup/SnapshotReader.cs`, `Tests/SnapshotContractTests.cs` và `Phone/tests/test_snapshot_v2.cpp` và `shared/schema/fixtures/snapshot-v2.hex`. Sửa `Core/Backup/BackupManager.cs`, `Core/Rpc/DarkLorRpcClient.cs`, `Phone/include/darklor/backup_stream.h`, `Phone/src/backup_stream.cpp`, `Phone/src/rpc_protocol.cpp`, `Phone/src/main.cpp`, `Phone/CMakeLists.txt`, `Tests/Harness/MockDarkLordServer.cs`, `Tests/BackupDeviceTests.cs`, `shared/schema/rpc-v1.md`.

**Giao diện** · Nhận `SnapshotRef` và `ProfileRevision.FromPair`. Tạo `SnapshotInfo(Guid Id, string TargetHash, Guid Epoch, long Revision, ProfileRevision Profile, string ArchiveHash)` và `SnapshotReader.VerifyAsync(Stream source, string metadataJson, CancellationToken ct) : Task<SnapshotInfo>`. Giữ magic 8 byte `DLBKV1\0\n`, big-endian và digest cuối. Dùng `BACKUP_STREAM` với `contract=2`, `scope=profile` và `snapshot_id`. Tên định dạng RPC mới `darklor-v2`.

- [ ] Viết `NativeSnapshotRoundTripsOnHost` dùng cùng bộ byte giả sinh từ C++ cho xUnit. Kiểm `Assert.Equal(7L, info.Revision)`, `Assert.Equal(expected.KvHash, info.Profile.KvHash)`. `RejectValidOuterHashWithMissingJson` sửa danh sách mục rồi tính lại hash vỏ, vẫn phải bị từ chối. Test thêm trùng mục, dư byte, mục lạ, gói thiếu, SHA sai, phiên bản lạ, vượt giới hạn và cắt giữa luồng.
- [ ] RED · `test_changer_phone test_snapshot_v2` và `Test-ChangerHost SnapshotContractTests`. Phiên bản hiện tại chỉ có số mục, không đủ chứng minh phạm vi.
- [ ] Manifest bắt buộc `version=2`, `snapshot_id`, `target_hash`, `store_epoch`, `revision`, `requested=["profile"]`, `included=["profile"]`, `missing=[]`, `entries=[{name,bytes,sha256}]`. Chỉ nhận `MANIFEST.json` và đúng hai tệp R5. `entries` chỉ kê hai tệp dữ liệu. Metadata ngoài ghi ID, nguồn, epoch, revision, nhãn, UTC, số byte, hash toàn bộ. Kiểm đủ cả ba lớp hash và cặp KV/JSON. Bản v1 giữ chế độ xem.
- [ ] Ấn định trần mới cho profile-only là 2 MiB mỗi archive v2, KV tối đa 65536 byte, JSON tối đa 1 MiB. Kiểm trước khi cấp phát ở `ReadFrame` và khi đọc bên host. Với nhánh cũ vẫn kiểm sát biên 480/512 MiB bằng header giả, không cấp phát theo kích thước thử. Kiểm số học tràn, dung lượng tạm trước khi ghi và trường hợp hết dung lượng giữa chừng.
- [ ] Thêm fixture sinh xác định và lưu mẫu đã duyệt ở `shared/schema/fixtures/snapshot-v2.hex`. CTest so byte thật với mẫu, xUnit giải mã cùng mẫu. Cấm cập nhật mẫu tự động lúc chạy test. Chỉ công bố sau khi `SnapshotReader` kiểm dữ liệu thật, giữ `snapshot_v2` tắt trên máy thực tới T11.
- [ ] GREEN · Chạy lại hai lệnh RED và `Test-ChangerHost BackupDeviceTests`. Một byte bị đổi hoặc gói thiếu không được sinh bản đã xác minh.
- [ ] Commit `git commit -m "feat(backup): validate scoped configuration snapshots across host and daemon"`.

### T11 · Khôi phục đúng máy qua cùng đường giao dịch

**Tệp** · Tạo `Tests/RestoreWorkflowTests.cs`. Sửa `Core/Backup/BackupManager.cs`, `Core/Devices/ChangeWorkflow.cs`, `Core/Rpc/DarkLorRpcClient.cs`, `UI/Tabs/BackupRestoreTab.cs`, `UI/Tabs/DevicesChangeTab.cs`, `API/DarkLorApiServer.cs`, `Phone/src/rpc_protocol.cpp`, `Phone/include/darklor/profile_transaction.h`, `Phone/src/profile_transaction.cpp`, `Phone/src/backup_stream.cpp`, `Phone/tests/test_snapshot_v2.cpp`, `Tests/DarkLorApiWiringTests.cs`, `Tests/BackupDeviceTests.cs`, `shared/schema/rpc-v1.md`.

**Giao diện** · Tái dùng `BackupManager.RestoreToDeviceOutcomeAsync(string hwSerial, string archivePath, CancellationToken ct) : Task<OperationResult>`. Tạo `ChangeWorkflow.RestoreAsync(string serial, Guid snapshotId, CancellationToken ct) : Task<OperationResult>` và `BackupManager.EnsureCurrentAsync(DarkLorRpcClient client, OperationEntry entry, CancellationToken ct) : Task<SnapshotRef>`. RPC `RESTORE_STREAM` v2 có `op_id`, epoch, revision hiện tại dự kiến, đích và hash archive.

- [ ] Viết `WrongDeviceNeverReceivesRestore` với hai mock có capability đầy đủ, kiểm `Assert.DoesNotContain("RESTORE_STREAM", b.CommandHistory)`. `RestoreCreatesNewRevision` thử A@7 → B@8 → A@9, `Assert.Equal(9L, current.Revision)` và `Assert.Equal(a.KvHash, current.KvHash)`. Thử mất metadata, thay tệp sau kiểm, đổi epoch, thiếu dung lượng, đúng hash truyền nhưng dữ liệu đọc lại sai, mất kết nối và lệnh tranh từ host khác.
- [ ] RED · `Test-ChangerHost RestoreWorkflowTests` và `test_changer_phone test_snapshot_v2`. Sai đích phải bị từ chối đúng lý do trên đường đã bật, không đạt chỉ nhờ cờ khóa chung.
- [ ] Từ danh sách đã công bố chỉ chọn theo ID. Mở một handle chỉ đọc loại trừ ghi và đổi tên trong lúc xác minh/truyền. So khớp metadata với manifest và `STATUS` xác thực. Hiển thị bản gốc, đích, revision, hai mục sẽ thay và các phần được giữ. Từ chối đường dẫn tùy ý trong API mới. `POST /v2/restore/preview` và `POST /v2/restore/confirm` dùng quy tắc xác nhận T06.
- [ ] Giữ một khóa host và một quyền sở hữu trên daemon xuyên suốt. `BEGIN_OPERATION` giữ chỗ theo `op_id`, đích, epoch, revision, hai hash hiện tại. Daemon tự kết thúc quyền giữ chỗ khi đã ghi biên nhận cuối hợp lệ hoặc từ chối chắc chắn. Trường hợp chưa rõ giữ chặn. Khi đứt kết nối sau giữ chỗ nhưng trước ghi, cho phép đóng tường minh theo T07 nếu trạng thái vẫn là `reserved` và lệnh ghi chưa được nhận. Không giải phóng chỉ dựa vào thời gian. Bản sao chỉ đọc độc lập không cần đặt chỗ ghi.
- [ ] Trước cả Change và restore, xác minh lại hoặc tạo bản hiện tại theo R5. Thiếu bản tốt thì dừng với `SNAPSHOT_REQUIRED`. Sau xác nhận, daemon kiểm lại tệp, tách cặp trong vùng tạm rồi gọi T07 với revision hiện tại. Không gọi đường giải nén trực tiếp cũ. Dùng T08–T09 để xác nhận sau reboot. Cho phép restore bản trước bằng giao dịch mới. Ngoài phạm vi luôn nguyên vẹn.
- [ ] Chỉ bật `snapshot_v2` khi cả hai chiều đạt. Backup riêng không tự Change. Với `then_change=true` cần preview đã xác nhận và bản sao khớp. Thử `Assert.Equal(0, fake.CountCommands("APPLY_AND_REBOOT"))` khi backup chưa đủ và `Assert.Equal(1, fake.CountCommands("APPLY_AND_REBOOT"))` khi đủ. Gọi API cũ thiếu xác nhận trả lỗi rõ ràng.
- [ ] GREEN · Chạy lại hai lệnh RED, `Test-ChangerHost DarkLorApiWiringTests` và `Test-ChangerHost BackupDeviceTests`. Cả phục hồi và quay lui qua cùng chốt, không khóa lồng, không sửa ngoài hai tệp và biên nhận giao dịch.
- [ ] Commit `git commit -m "feat(restore): require same-device preflight rollback snapshot and readback"`.

### T12 · Lô có kết quả riêng và hủy được

**Tệp** · Tạo `Core/Devices/BatchChangeRunner.cs`, `Tests/BatchChangeTests.cs`. Sửa `UI/Tabs/DevicesChangeTab.cs`, `UI/Controls/DeviceFleetPanel.cs`, `UI/MainForm.cs`, `Tests/UiWiringTests.cs` và `Tests/UxAndBackupPolishTests.cs`.

**Giao diện** · Dùng `ChangeWorkflow.RunAsync` và `ChangeStepProgress`. Tạo `BatchTarget(string Serial, ChangePreview Preview)`, `BatchItem(string Serial, OperationResult Result, OperationResult? FollowUp)` và `BatchChangeRunner.RunAsync(IReadOnlyList<BatchTarget> targets, CancellationToken ct) : Task<IReadOnlyList<BatchItem>>`. Giữ wrapper `ChangeSingleAsync(string serial, bool randomFresh, bool deepWipe) : Task<OperationResult?>` và `ChangeBatchAsync(IReadOnlyList<string> serials, bool randomFresh, bool deepWipe, string? wipeModeOverride = null) : Task<OperationResult?>`. Wrapper nhiều máy trả tổng hợp và đính kèm số lượng, giao diện dùng danh sách chi tiết.

- [ ] Viết `FirstFailsLastPasses` với `Assert.Equal(2, rows.Count)` và `Assert.Single(rows.Where(x => x.Result.IsVerified))`. `CancelBeforeThird` kiểm `Assert.Equal(0, c.CountCommands("APPLY_AND_REBOOT"))` và vẫn đủ 3 dòng. Lặp quy mô 1, 5, 10 máy, đổi thứ tự và cắm C giữa chừng. Kiểm tiến độ VI/EN và lỗi cài ứng dụng sau khi profile đạt.
- [ ] RED · `Test-ChangerHost BatchChangeTests`. Lỗi ban đầu là chỉ giữ kết quả cuối hoặc xóa tiến độ các máy trước.
- [ ] Tạo trước và chốt mọi preview, chạy tuần tự. Dùng token từ UI. Hủy trước gửi ghi `Failed/CANCELLED_BEFORE_SEND`, sau gửi ghi `Unverified`, mục chưa chạy vẫn có dòng. Giữ lịch sử riêng theo serial. Không chuyển tác vụ khi đổi cổng. Nếu ứng dụng đóng, ghi danh sách đã chốt dưới dạng hash và mã tác vụ, mục chưa khởi chạy không tự chạy khi mở lại.
- [ ] Chỉ tổng hợp `Verified` khi tất cả bước bắt buộc của mọi máy đều đạt. Nếu có lỗi một phần, ghi `Unverified/BATCH_PARTIAL` và số đạt. Nếu tất cả bị từ chối trước ghi, trả `Failed`. Tách kết quả cài ứng dụng tùy chọn ra `FollowUp` và hiển thị lỗi đó riêng. Giữ các bước tiến độ `rebooting`, `booting`, `booted_preparing`, `verify_status` hiện có.
- [ ] GREEN · `Test-ChangerHost BatchChangeTests`, `Test-ChangerHost UiWiringTests` và `Test-ChangerHost UxAndBackupPolishTests`. A lỗi B đạt phải hiện 1/2 và chỉ đúng B ở trạng thái sẵn sàng.
- [ ] Commit `git commit -m "feat(fleet): retain per-device outcomes across cancellation and reconnect"`.

## D · Kiểm chứng trước khi mở tính năng

### T13 · Chứng minh giới hạn của reset chọn lọc trên dữ liệu tự tạo

**Tệp** · Tạo `tools/s9-fixtures/app_fixture.py`, `tools/s9-fixtures/test_selective_restore.py`, `docs/testing/s9-selective-restore.md`. Chỉ dùng thư mục thử mới, Python chuẩn và `sqlite3`. Không nối lệnh reset vào UI hay daemon sản phẩm.

**Giao diện** · Tạo `export_fixture(root: Path, app: str) -> Path`, `reset_fixture(root: Path, app: str, snapshot: Path) -> None`, `restore_fixture(root: Path, app: str, snapshot: Path) -> None` và `measure(root: Path, app: str) -> dict`. Chỉ chấp nhận thư mục do fixture tạo và hai tên A/B. Chỉ A được reset.

- [ ] Viết `test_reset_a_preserves_b_and_restores_rows` với `self.assertEqual(measure(root,"A"), before_a)` sau restore và `self.assertEqual(measure(root,"B"), before_b)` sau từng bước. Test thiếu gói, sai phạm vi, không có bản sao, quyền bị từ chối, thiếu chỗ, dữ liệu đổi giữa lúc sao lưu và reset, SQLite đang ghi, lỗi giải nén và gián đoạn.
- [ ] RED · `python -m unittest discover -s tools/s9-fixtures -p test_selective_restore.py -v`. Thiếu fixture hoặc không phục hồi đủ dữ liệu mẫu.
- [ ] Mỗi ứng dụng có marker khác nhau, một tệp tĩnh và 3 hàng SQLite. Chụp bằng SQLite backup API ở một mốc nhất quán. So số hàng và giá trị đã sắp theo khóa, hash tệp tĩnh, kiểm marker. Thử phục hồi vào vùng tạm trước reset, dùng version của dữ liệu để dừng khi xuất hiện ghi mới. Nếu trạng thái không chắc chắn thì không reset.
- [ ] GREEN · Lặp lệnh RED. Đạt 3 vòng A với B không đổi, tất cả ca lỗi dừng. Tài liệu ghi rõ đây là mô phỏng logic. Chưa có kiểm chứng ứng dụng Android tự quản trên Enforcing thì Full và reset ứng dụng thật tiếp tục bị khóa.
- [ ] Commit `git commit -m "test(restore): verify selective recovery with isolated app fixtures"`.

### T14 · Nghiệm thu riêng một máy và lô

**Tệp** · Tạo `host/DarkLor.DeviceTests/S9RecoveryDeviceTests.cs`, `tools/release/Test-S9Evidence.ps1`, `tools/release/Test-S9Evidence.Tests.ps1` và `docs/testing/s9-changer-acceptance.md`. Sửa `README.md`, `CHANGELOG.md` và `UI/Tabs/ApiSettingsTab.cs`. Dùng `HardwareDeviceFactAttribute` có sẵn trong `host/DarkLor.DeviceTests/LiveChangeDeviceTests.cs`, không đưa test thiết bị vào test mặc định.

**Giao diện** · Script `Test-S9Evidence.ps1 -EvidenceRoot <dir> -Gate single|batch` trả 0 khi đủ chứng cứ, 1 khi sai, 2 khi thiếu. Mỗi bản ghi có `commit, host_build, rom_build, target_hash, store_epoch, op_id, before_revision, after_revision, snapshot_id, boot_changed, readback_match, preserved, outcome`. Tách riêng dữ liệu fixture và máy vật lý. Trường `device_kind` chỉ nhận `fixture` hoặc `physical`. Thêm `run_id, cycle_id, phase, transport` với `phase` là `change` hoặc `restore` để đếm đúng từng vòng và phân biệt hai máy trong một lô.

- [ ] Viết test script tự chạy với dữ liệu giả. Kiểm `if ($LASTEXITCODE -ne 2) { throw "missing evidence accepted" }` cho 0 dòng, bản ghi lặp, chỉ một máy khi yêu cầu lô và thiếu lần đọc lại. Kiểm mã 1 khi sai hash hoặc mất dữ liệu. Thêm `ProfileRoundTripOnExplicitS9` chỉ chạy khi có `DARKLOR_DEVICE_TEST_SERIAL` và cờ riêng `DARKLOR_S9_FIXTURE_OPT_IN=1`. Trước ghi phải xác minh đúng serial thử, đúng nền máy và snapshot quay lui hợp lệ.
- [ ] RED · `pwsh -File tools/release/Test-S9Evidence.Tests.ps1` phải cho thấy thiếu bộ kiểm hoặc chấp nhận nhầm hồ sơ trống.
- [ ] Triển khai kiểm tra từng lượt, phân biệt `NOT RUN` và lỗi. Chỉ tính 3 vòng hoàn chỉnh A → B → phục hồi A trên cùng S9+, revision tăng và hai lần đổi phiên boot từng vòng. Dữ liệu ngoài phạm vi còn nguyên. Kiểm lô cần thêm một lượt đồng thời có 2 máy vật lý khác nhau, không dùng cùng thiết bị qua hai transport. Fixture không được tính vào số máy thật.
- [ ] GREEN ngoại tuyến · `dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj -c Release`, `test_changer_phone 'test_.*'`, hai script kiểm publish và chứng cứ, lệnh Python T13. Không lỗi, không lọc mất các ca cũ. Chạy `mka darklord` ở cây Android như mục dựng bản, ghi nhận kết quả Soong riêng.
- [ ] Nghiệm thu có kiểm soát · Khi đã có S9+ thử nghiệm tách dữ liệu, chạy riêng `dotnet test host/DarkLor.DeviceTests/DarkLor.DeviceTests.csproj -c Release --filter FullyQualifiedName~S9RecoveryDeviceTests` trong môi trường opt-in. Lưu kết quả đã che dữ liệu ở `out/s9-acceptance/`. Test bị skip, thiếu máy, thiếu build hoặc thiếu vòng phải ghi `NOT RUN` và giữ cổng tương ứng đóng.
- [ ] Đối chiếu `pwsh -File tools/release/Test-S9Evidence.ps1 -EvidenceRoot out/s9-acceptance -Gate single` và chạy riêng với `-Gate batch`. Ghi đúng trạng thái từng tính năng vào release notes. Đồng bộ ví dụ API với endpoint thực qua mock. Khi có thành công sai hoặc dữ liệu thay đổi ngoài phạm vi, tắt ghi, bảo toàn bản sao, đối soát tác vụ tồn rồi mới quay lại bản phần mềm tương thích.
- [ ] Commit `git commit -m "test(release): separate single-phone and fleet acceptance evidence"`.

## Bảng quyết định giao bản

| Câu hỏi của người vận hành | Phải thấy | Nếu chưa đủ |
|---|---|---|
| Tôi sắp thay đổi máy nào và dữ liệu nào? | Preview đúng máy, phiên bản, nhóm thay đổi, `none` và bản sao quay lui | Dừng trước ghi |
| Máy đã đổi sang bản mới chưa? | Ba cột khớp, boot mới khi cần, có biên nhận | Chưa xác minh, chỉ kiểm tra lại |
| PC tắt giữa chừng có phát lại không? | Mã cũ, đúng số lần ghi, nhật ký và truy vấn khớp | Khóa tác vụ mới trên đúng máy đó |
| Bản sao này khôi phục được gì? | Đúng hai tệp cấu hình, thiết bị và epoch khớp, kết quả đọc lại đạt | Từ chối restore, giữ nguyên bản cũ |
| Có thể bật chạy hàng loạt chưa? | Cổng một máy đạt, lô giả lập đạt, bằng chứng 2 S9+ vật lý | Giữ chế độ một máy nếu cổng đó đạt |
| Đã hỗ trợ Full App+Data chưa? | Cần một đợt nghiệm thu riêng trên ứng dụng tự quản, Enforcing và phục hồi thật | Tiếp tục khóa Full |

**Khi bắt đầu triển khai** · Tách một nhánh từ commit đã đối chiếu, làm T01 trước. Đề xuất dùng Superpowers theo từng tác vụ với một lượt review độc lập sau mỗi commit, đặc biệt ở T07 và T11. Nếu chạy trong một phiên duy nhất, giữ nguyên các điểm dừng A–D và review toàn bộ nhánh trước nghiệm thu.
