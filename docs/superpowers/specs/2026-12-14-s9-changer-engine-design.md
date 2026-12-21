# Changer Info trên Galaxy S9+ · Thiết kế vòng đời profile và phục hồi

**Đề xuất ngày 14/12/2026** · Mốc đọc mã `main@22ffc70`, `v0.9.0-beta.1` · [Kế hoạch triển khai](../plans/2026-12-14-s9-changer-engine.md)

## 1. Sau một lần bấm Change

Trên Samsung Galaxy S9+ `SM-G965N / star2lte` chạy nền LineageOS 20, người vận hành chọn máy A, xem trước thay đổi, giữ dữ liệu, bấm một lần rồi có thể đóng PC khi điện thoại đang khởi động. Mở lại PC phải thấy đúng tác vụ của A, biết bản cấu hình nào đã được nạp, bước nào còn thiếu bằng chứng và cách trở lại cấu hình trước đó. Máy B vừa cắm vào không nhận lệnh. Nếu không thể chứng minh kết quả, giao diện chỉ cho đối soát hoặc chuyển sang xử lý thủ công.

**Đơn vị phát hành** là một luồng Change có thể kiểm tra từ WinForms/API → RPC → daemon → khởi động → đọc lại. Dùng lại profile hiện tại, Zero-ADB, ADB bảo trì, Scrcpy và các bước tiến trình hiện có. Hoãn Launcher, SystemUI, đổi thương hiệu ROM, OTA, mở rộng danh mục mẫu máy và mọi thay đổi về cơ chế chứng thực. Kế hoạch này chỉ quản lý cấu hình và dữ liệu thử nghiệm của Changer Info.

**Bốn mốc triển khai.** Mốc A chặn tác vụ sai và giữ bản sao tốt. Mốc B kiểm tra Change giữ dữ liệu cho một máy bằng giả lập. Mốc C cho phép phục hồi cấu hình đã kiểm tra và báo cáo theo lô. Mốc D nghiệm thu riêng một máy và nhiều máy. Chỉ sau khi có thể phục hồi mới thử ghi trên máy vật lý. Reset dữ liệu ứng dụng chỉ được nghiệm thu trong môi trường thử biệt lập, có bước quyết định phát hành riêng.

## 2. Căn cứ trên bản beta.1

| Bằng chứng | Điều có thể kết luận |
|---|---|
| `host/DarkLor.Tests` trên bản sao Git, loại riêng `ReviewSafetyTests` | 131/131 test hiện có đạt. Các tình huống dưới đây cần thêm vào test được Git quản lý. |
| CMake và CTest trên cùng commit trong container tách mạng | 6/6 test hiện có đạt. Hai trường hợp `tar` bên dưới chạy riêng. |
| `NoBackend_ExplicitNoneMustStayNone`, `UncheckedRowsMustNotBecomeBatchTargets` | API lưu `standard` khi nhận `none`. Bảng không tick dòng nào vẫn chọn `DEMO-A`. |
| `MismatchedTargetMustStopBeforeRestore`, `ArchiveMustSurviveMetadataSharingViolation` | Mock nhận `RESTORE_STREAM` cho B từ bản sao A. Ghi trùng tên thay byte cũ trước khi ghi metadata thất bại. |
| `ReadOnlyFallbackMustSurviveBadJson` | Dựng form với JSON hỏng ném `JsonException` sau nhánh dự kiến chỉ đọc. |
| Daemon C++ với gói giả trong container tách mạng | Nén chuẩn có 3 mục. Khi `tar` trả 42, nén vẫn báo thành công với 1 mục. Giải nén trả 42 vẫn báo thành công và khớp hash đầu vào. |
| `CHANGELOG.md`, mục Known Beta Limitations | Full App+Data gặp giới hạn trên máy Enforcing. Không suy ra đã sao lưu dữ liệu ứng dụng từ việc truyền file thành công. |

Các ca bổ sung dùng bản sao `22ffc70b171a9bfd878a8ed47740b438da756adc`. Bộ tái hiện cục bộ ở `out/review-20261214-36fdc48/checks/` mang tên lần review trước, nằm ngoài Git. Chuyển các khẳng định vào test chính thức để clone mới chạy độc lập. Chưa thử trên điện thoại ở lần lập kế hoạch này.

**Điểm học từ MiChanger.** Giữ cách xem lịch sử và đi từ sao lưu đến tác vụ kế tiếp trong cùng một luồng thao tác. Với DarkLor, luôn hiển thị rõ phạm vi và để `then_change=false` mặc định. Phân loại thư mục `mi_info.json` để người dùng biết nguồn, từ chối khôi phục khi chưa có bộ chuyển đổi được kiểm chứng. Dùng lại `OperationResult`, `DeviceJobCoordinator`, `ProfileV1` và bộ kiểm tra SHA hiện có.

## 3. Ràng buộc chung

- Đích `SM-G965N / star2lte`, Windows `net10.0-windows`, daemon `C++20`, `CMake >= 3.22`, cả CMake và Soong. Giữ `ProfileMeta.SchemaVersion = 1` và `ProfileKvEncoder.MaxProfileKvBytes = 65536`.
- Mặc định `mode=none`, `ProxyAction.Keep`, `then_change=false`. Không chọn máy thì không ghi. Phạm vi bị từ chối phải dừng trước lần ghi đầu tiên.
- Không tự thử lại lệnh ghi. Đối soát chỉ đọc. Không nới SELinux, không dùng dữ liệu thật trong test tự động, không ghi bí mật, JSON/KV thô hoặc nội dung ứng dụng vào log.
- Tách `Accepted`, `Unverified`, `Verified`, `Failed` theo `OperationOutcome` hiện có. Bảo toàn dữ liệu ưu tiên hơn bật tính năng cho client cũ.

### R1 · Cố định máy và phạm vi

Dòng đang xem chỉ để xem. Tick là đồng ý đưa máy vào bản xem trước. Đích đã xác nhận được lưu theo serial phần cứng mà daemon báo sau xác thực. Dùng cùng bộ so sánh `OrdinalIgnoreCase` cho danh sách và khóa, chuẩn hóa serial ASCII bằng `Trim().ToUpperInvariant()`, lưu dấu SHA-256 của dạng chuẩn trong nhật ký cục bộ. Hai đường truyền cùng máy chỉ tạo một mục. Nếu serial trống, mâu thuẫn hoặc trùng trên hai thiết bị không phân biệt được, dừng. Quét bị hủy giữ nguyên danh sách tốt cuối. Khi một máy biến mất thì bỏ tick. Máy mới và máy quay lại đều phải chọn lại cho lượt mới.

Xem trước gồm số máy, serial rút gọn, phiên bản hiện tại → dự kiến, nhóm cấu hình khác nhau, dữ liệu sẽ giữ, có reboot hay không. UI bỏ qua danh sách xóa đã lưu khi `none`. Yêu cầu tường minh vừa `none` vừa chứa hành động xóa trả `SCOPE_CONFLICT`. Thiếu mode dùng `none`. Chuỗi rỗng được truyền rõ, giá trị lạ hoặc lặp trả `INVALID_WIPE_MODE`. `lite`, `standard`, `deep`, `factory_reset`, cờ xóa bộ nhớ, gỡ ứng dụng hoặc thay proxy gộp phải bị từ chối trong luồng giữ dữ liệu. Không đổi tên “Factory” thành một thao tác mạnh hơn. Không bật một tổ hợp chưa nghiệm thu.

### R2 · Hợp đồng tương thích và revision

**Đề xuất chuyển API.** UI vẫn xem trước và xác nhận bằng thao tác trực tiếp. API dùng hai bước `POST /v2/change/preview` rồi `POST /v2/change/confirm`, tương tự cho `restore`. Mã xem trước chỉ dùng một lần trong 5 phút, gắn với đích và phiên bản đã đọc. Nếu host khởi động lại trước xác nhận thì tạo preview mới. Sau xác nhận, theo dõi qua nhật ký. Client `GET` cũ muốn ghi nhận `CONFIRMATION_REQUIRED` khi đầu vào hợp lệ và có backend. Đây là thay đổi hành vi cần thông báo trước khi nâng cấp.

Giữ khung RPC v1 dạng chuỗi. Mở rộng `STATUS` sau xác thực bằng `contract=2`, `capabilities` phân cách bằng dấu phẩy, `hw_serial`, `store_epoch`, `revision`, `boot_session` và `recovery_state`. Epoch là UUID ngẫu nhiên theo kho trên máy. Mất cache tạo epoch khác và chặn tự ghép lịch sử cũ. `boot_session` phải đến từ phiên khởi động hệ thống độc lập với profile. Không nhận ID trong profile hoặc kết nối TCP mới làm bằng chứng reboot.

| Host / daemon | Quyền trong luồng này |
|---|---|
| Mới / cũ hoặc thiếu trường bắt buộc | Chỉ xem trạng thái, báo `UPGRADE_REQUIRED` trước ghi. |
| Cũ / mới | Lệnh thay đổi cấu hình, restore hoặc xóa cũ thiếu hợp đồng bị từ chối trước tác dụng phụ. |
| Mới / mới | Cần `profile_txn,readback_v1` cho Change, thêm `snapshot_v2` cho backup/restore. Tính năng không biết được bỏ qua. |
| Cũ / cũ | Ngoài bảo đảm của bản mới. Không tự cài hạ cấp hoặc chuyển giao một tác vụ đang dở. |

Một yêu cầu chứa `op_id` UUID, `target_hash`, `store_epoch`, `expected_revision`, `profile_id`, `kv_sha256`, `json_sha256` và `mode=none`. Băm từng chuỗi UTF-8 đúng byte gửi đi, không BOM, hex thường. Giữ nguyên checksum nhúng sẵn của KV. Băm riêng các tệp tránh nhập nhằng. Revision là số nguyên 64 bit không âm tăng trên từng máy, độc lập với phiên bản schema. Khởi đầu 0 với cấu hình cũ chỉ khi đối chiếu được cặp KV/JSON. Nếu chỉ có KV, đánh dấu `legacy_unpaired` và giữ chỉ đọc. Kho trống hoàn toàn được khởi tạo ở 0. Không tự ghép tệp.

Chỉ nhận yêu cầu đúng epoch và revision. Cùng mã và cùng toàn bộ thông số đã nhận trả lại trạng thái cũ, không thực thi lần hai. Mã trùng mà khác nội dung trả `OP_CONFLICT`. Mã mới dựa trên revision cũ trả `STALE_REVISION`. Lưu bằng chứng hoàn tất của lần gần nhất và lần đang dở. Lượt cũ hơn không còn bằng chứng phải trả `UNKNOWN_OPERATION` hoặc `STALE_REVISION`. Một thay đổi nội dung thành công tăng revision một lần. Cặp byte đã trùng được báo `NO_CHANGE` và không reboot, không tăng revision.

### R3 · Ghi cấu hình và phục hồi sau gián đoạn

Host khóa theo máy, daemon khóa trên mọi kết nối. Một chuỗi backup rồi Change giữ cùng quyền sở hữu từ lúc kiểm tra tới khi đối soát. Mọi đường ghi vào cùng trạng thái, kể cả sửa nóng, phải đi qua chốt kiểm tra hoặc bị chặn. Khóa bộ nhớ không thay thế dấu tác vụ đang dở trên đĩa.

**Điểm công bố cấu hình là lần đổi tên nguyên tử của `profile.kv`.** `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch` đọc KV rất sớm. Giữ nguyên đường dẫn đó. Lưu cặp trước, cặp mới và biên nhận riêng trong thư mục hạn chế quyền cùng hệ thống tệp. Đồng bộ tệp và thư mục cha trước khi chuyển bước. Kiểm chứng KV mới trước đổi tên. Chỉ công bố tệp JSON đi kèm và revision sau khi KV đã chọn phiên bản. Khóa đọc cặp cho đến khi hoàn tất. Không để một đường đọc JSON đơn lẻ sử dụng cặp lỗi. Trước khi bật tính năng, rà soát tất cả nơi đọc cả hai tệp.

| Dừng tại đâu | Lúc tiến trình hoặc máy khởi động lại |
|---|---|
| Chưa công bố KV và KV cũ khớp | Giữ cặp trước, báo chưa áp dụng. Dọn chính thư mục tạm đã xác minh thuộc tác vụ đó. |
| KV mới khớp nhưng JSON hoặc biên nhận còn thiếu | Hoàn tất cặp từ bản đã đồng bộ, ghi đúng revision dự kiến một lần. Không tự khởi động lại máy. |
| KV hai phía giống nhau nhưng JSON khác, hash lạ, mất epoch hoặc thiếu tệp phục hồi | Từ chối trước ghi khi có thể phát hiện sớm. Nếu đã gián đoạn, `RECOVERY_REQUIRED`, không suy đoán. |
| Đã công bố nhưng chưa chứng minh boot mới | Giữ `Unverified`. Cho phép kiểm tra lại. Không tự gửi Change lần nữa. |

Khôi phục bản trước là yêu cầu mới có mã mới và revision tăng. Giữ một cặp đã xác minh gần nhất trên máy đến khi bản tiếp theo được xác nhận. Bản sao bền vững nằm trên PC. Không cam kết khôi phục dữ liệu đã xóa bằng cách lùi revision.

**Nhận kho cũ.** Ở lần đọc cấu hình đầu tiên, host giải mã JSON theo schema v1, từ chối khóa lặp, trường lạ và phiên bản lạ. Chạy `ProfileValidator.Validate` rồi `ProfileKvEncoder.Encode`. Byte KV phải trùng tuyệt đối với KV gửi kèm và `META_PROFILE_ID` phải trùng `ProfileMeta.ProfileId`. Trường hợp lệ chỉ có trong JSON được giữ theo hash của toàn tệp. Kiểm tra này áp dụng cho nhập kho cũ, preview, sao lưu và phục hồi. Daemon kiểm tra checksum KV, hai hash, ID và revision. Kho chưa có cặp hợp lệ chỉ cho chẩn đoán. Đường tạo profile đầu tiên trên máy trống nằm ngoài bản phát hành này.

### R4 · Chứng minh kết quả

Tách ba cột **Yêu cầu**, **Daemon báo**, **Đọc lại**. Đối chiếu máy, epoch, mã tác vụ, revision và hai hash. Sau reboot cần phiên boot khác lúc gửi, hệ thống sẵn sàng và biên nhận nạp cấu hình phát sinh trong phiên đó. `READBACK` mở lại hai tệp, tính lại hash, đọc biên nhận thực tế. Không sao chép hash từ yêu cầu hoặc từ `STATUS`. `EARLY_INIT` hiện gọi lại thao tác đẩy trạng thái nên không dùng nó để đối soát. Với `NO_CHANGE` chỉ xác nhận cấu hình hiện có nếu đọc lại khớp và có biên nhận nạp của phiên hiện tại.

`Verified` chỉ chứng minh phạm vi được ghi rõ, chẳng hạn “Cấu hình đã nạp”. Không suy ra mọi ứng dụng đều quan sát cùng dữ liệu. `Accepted` dành cho tác vụ đang chờ. Lỗi từ chối chắc chắn trước ghi là `Failed`. Mất kết nối, thiếu bằng chứng, kết quả từng phần hoặc hủy sau khả năng đã gửi là `Unverified` kèm mã lý do. Không tự gửi lại ngay cả lúc mất ACK. Đóng PC rồi mở lại chỉ gửi truy vấn. Khi kết quả chưa rõ, giữ chặn thao tác ghi tiếp trên máy đó.

**Nguồn biên nhận.** `darklord --early-init` của bản ROM mới đối soát R3 trước khi thực hiện bước nạp hiện có. Nó lưu kết quả thực cùng epoch, revision, hash KV, mã tác vụ đang áp dụng và mã phiên do bước khởi động tạo một lần. Khởi động lại riêng daemon không được thay mã phiên. Chỉ cấp trạng thái đã nạp khi bước này hoàn tất, đầu vào khớp phiên bản đã công bố và hệ thống đã sẵn sàng. Chứng cứ này giới hạn ở bước nạp của DarkLor. Không khẳng định đã đo độc lập từng thành phần Android đọc trước đó.

**Giải tỏa tác vụ.** Khi mở lại, host đã xác thực có thể truy vấn tác vụ gần nhất trên máy kể cả khi PC cũ hỏng. Đủ chứng cứ R4 thì kết thúc. Khi daemon có biên nhận từ chối cuối cùng và cặp cũ còn nguyên, kết thúc `Failed`. Nếu không thấy mã tác vụ thì chưa kết luận nó bị từ chối. Cho phép người vận hành chọn “Đóng yêu cầu chưa nhận” sau khi xem lại máy và revision. Daemon phải kiểm tra nguyên tử không có giao dịch đang chạy, cặp cũ còn nguyên và ghi dấu từ chối bền vững cho mã đó trước khi mở khóa. Lệnh đến muộn mang mã cũ phải bị từ chối. Giữ dấu đến khi revision thay đổi. Nếu KV mới đã công bố nhưng chưa có boot mới, người vận hành có thể chủ động khởi động lại rồi đối soát. `RECOVERY_REQUIRED` chỉ thoát qua quy trình bảo trì có đối chiếu bản tốt cùng máy. Nếu thiếu bản tốt, giữ chỉ đọc.

### R5 · Bản sao và phạm vi khôi phục

Mặc định chỉ sao lưu cấu hình gồm `profile.kv` và `profile.json` đã đối chiếu. Không gộp APK, dữ liệu ứng dụng, tài khoản, khóa hoặc cấu hình khác. Giao diện ghi rõ có gì trong bản sao. Giữ bộ chứa `DLBKV1`, thêm manifest `version=2` bên trong với nguồn, epoch, revision, mã bản sao, phạm vi yêu cầu/thực tế, danh sách mục kèm kích thước và SHA-256, mục thiếu và lý do. Kiểm tra danh sách này bằng cách đọc lại nội dung thực. Tên cũ `.tar.zst` không xác định định dạng. Bản v1 chỉ được liệt kê và kiểm tra, chưa cho ghi lên máy.

Lưu từng bản thành thư mục bất biến có ID riêng. Tên người dùng nhập chỉ là nhãn. Kiểm tra lại dữ liệu và metadata trong thư mục tạm cùng ổ đĩa, đổi tên cả thư mục một lần, không ghi đè. Giữ nguyên tất cả bản cũ khi lỗi. Khi phục hồi phải xác minh nguồn và đích, kích thước, định dạng, checksum, phiên bản, phạm vi, dung lượng và ứng dụng liên quan trước ghi. Đọc lại đúng tệp đã kiểm, tránh mở lại theo đường dẫn có thể đã đổi. Cả host và daemon cùng kiểm tra. Không xóa thành phần vắng. Mặc định cấm restore chéo máy hoặc epoch. Phục hồi cấu hình dùng cùng đường giao dịch R3 và kiểm chứng R4.

**Ranh giới dữ liệu ứng dụng.** Giữ Full bị khóa. Bài thử riêng dùng ứng dụng tự quản A có tệp đánh dấu và SQLite, ứng dụng B đối chứng. Mô phỏng lưu bằng API xuất/nhập của ứng dụng thử với dữ liệu bất biến, không truy cập thư mục riêng của ứng dụng khác. Chỉ cho reset dữ liệu mẫu A sau khi sao lưu đủ, xác minh đã có thể phục hồi và xác nhận A. Nếu thiếu quyền, thiếu gói, lỗi nén, giải nén, ghi dở, ổ đầy hoặc dữ liệu thay đổi ngoài giao dịch, dừng. Kiểm lại marker, số dòng, nội dung nghiệp vụ, hash tệp tĩnh của A và B còn nguyên. Đây là điều kiện cần cho thử nghiệm, không mở Full sản phẩm.

**Chốt trước khi ghi máy thật.** Mỗi Change hoặc restore cần `snapshot_v2` và bản cấu hình hiện tại đã xác minh trên PC đúng máy, epoch, revision và cả hai hash. Có thể dùng lại bản khớp tuyệt đối. Nếu thiếu, lập bản mới trong cùng tác vụ sau xác nhận. Khi chính thao tác được yêu cầu là backup, việc đã tạo bản sao không được tự kích hoạt Change. Khi restore, kiểm tra nguồn trước rồi lưu bản hiện tại để quay lui, không tạo chuỗi backup đệ quy.

**Giới hạn đề xuất cho máy thử.** Archive chỉ chứa cấu hình v2 tối đa 2 MiB, JSON tối đa 1 MiB. Nếu mẫu hợp lệ vượt mức, ghi nhận kích thước thực và xem lại hợp đồng trước khi phát hành. `BEGIN_OPERATION` giữ chỗ theo máy và revision trước khi chụp bản quay lui. Đối soát không được tự mở khóa bằng cách gửi lệnh ghi. Daemon hoàn tất quyền giữ chỗ khi có kết quả cuối đã lưu. Với tác vụ mới chỉ giữ chỗ, cho phép đóng tường minh theo R4 khi chứng minh chưa bắt đầu ghi.

### R6 · Nhiều máy, phát hành và quay lui

Giữ tiến độ VI/EN theo từng serial. Một lô trả đúng một kết quả cho mỗi đích đã chốt, kể cả chưa bắt đầu và đã hủy. Thử quy mô 1, 5, 10 máy giả. Chạy tuần tự trước. Khi A chưa xác minh và B thành công, hiển thị 1/2. Không báo thành công toàn tác vụ nếu còn bước bắt buộc lỗi. Tùy chọn cài ứng dụng ngoài phạm vi giao dịch cấu hình phải hiển thị riêng.

Chỉ đưa bản một máy vào thử nội bộ sau 3 vòng cấu hình A → B → khôi phục A trên S9+ thử nghiệm, có chứng cứ sau mỗi boot. Để bật lô cần thêm 2 máy vật lý cùng dòng trong một lần thử. Nếu chỉ có một máy thì giữ lô ở mô phỏng. Bản phát hành thiếu chứng cứ giữ chế độ đọc. Khi phát hiện kết quả sai, tắt quyền ghi, giữ lịch sử và bản sao, đối soát từng máy, rồi mới xem xét quay lại bản phần mềm tương thích. Không hạ cấp giữa giao dịch.
