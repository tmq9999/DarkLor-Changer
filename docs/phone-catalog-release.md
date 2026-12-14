# Kiểm kê điện thoại Android ngoại tuyến

Kỳ 2026-12-14-r4 dùng bản Google Play cập nhật ngày 13/12, hai kho cục bộ đã đóng băng và tài liệu công khai của từng hãng. Các tệp trong `shared/phone-catalog/vendors/` bổ sung dữ liệu lên bộ quy tắc gốc. `sources.lock.json` giữ mốc R1, `sources.r3.lock.json` giữ mốc R3. Kỳ R4 dùng `sources.r4.lock.json` cùng bảng bổ sung tại `supplements/2026-12-14-r4.json`. Chạy từ thư mục gốc dự án với Python 3.11+, PowerShell 7 và .NET 10 trên Windows.

## Tái lập bản kiểm kê

Giữ nguyên các bản nguồn trong `inputs/phone-catalog/<snapshot>/` theo đúng SHA-256. Hai JSON cục bộ, CSV của Google và các tài liệu HTML, PDF tham chiếu nằm ngoài Git. Có thể chạy bộ mẫu trong Git bằng cách trỏ cả thư mục nguồn và thư mục chứa khóa đến `tools/profile-builder/tests/fixtures/phone-catalog`. Không dùng bộ mẫu để công bố độ phủ.

```powershell
$cli = 'tools/profile-builder/build_phone_catalog.py'
$lock = 'shared/phone-catalog/sources.r4.lock.json'
$period = (Get-Content -LiteralPath $lock -Raw | ConvertFrom-Json).snapshot
$env:PHONE_CATALOG_ROOT = (Resolve-Path "inputs/phone-catalog/$period").Path
$run = "out/phone-catalog/$period/" + [guid]::NewGuid().ToString('N')
$env:PHONE_CATALOG_BUNDLE = "$run/a"
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
python -B -X utf8 -m unittest discover -s tools/profile-builder/tests -p 'test_phone_*.py' -v
python -B -X utf8 $cli inventory --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/inventory"
foreach ($name in 'a','b') {
    python -B -X utf8 $cli build --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/$name"
    python -B -X utf8 $cli verify --bundle "$run/$name"
}
$hash = (Get-FileHash "$run/a/manifest.json").Hash.ToLowerInvariant()
if ($hash -ne (Get-FileHash "$run/b/manifest.json").Hash) { throw 'Manifest mismatch' }
python -B -X utf8 $cli summary --bundle "$run/a" --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/report"
$env:PHONE_CATALOG_BUNDLE = (Resolve-Path "$run/a").Path
dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj --filter "FullyQualifiedName~PhonePropsCatalogTests|FullyQualifiedName~CatalogFilter_SupportsEditableMultiBrand_PartialModel_AndMultiOs|FullyQualifiedName~VietnameseImeFilters"
@{manifest_sha256=$hash; passed=$true} | ConvertTo-Json | Set-Content "$run/a.dotnet.json" -Encoding utf8NoBOM
$PSNativeCommandUseErrorActionPreference = $false
python -B -X utf8 $cli verify --bundle "$run/a" --require-complete
if ($LASTEXITCODE -notin 0,2) { throw 'Verification failed' }
```

Mã 0 của `verify` xác nhận cấu trúc và hash. Khi thêm `--require-complete`, mã 2 cho phép giao báo cáo tiến độ và giữ nguyên bản đã phát hành. Mã 1 chặn cả hai. Bản ghi thiếu chứng cứ xác định biến thể, trường hoặc ngày phát hành được tách ra trong `report/software-review.csv`. Nhãn OTA của kho cũ không đủ để xác nhận kênh ổn định. Không chuyển bản beta sang kênh ổn định.

## Đọc kết quả

Mở `report/index.html` trên máy để tìm theo hãng, tên, mã máy hoặc thị trường. Có thể xếp từ cũ đến mới theo ngày đầu của khoảng mở bán sớm nhất có nguồn. Máy chưa có mốc nằm cuối danh sách. `phones.csv` liệt kê tên ứng viên, ngày mở bán có nguồn, liên kết tài liệu và số biến thể. Mốc bán đầu tiên là mốc sớm nhất đã xác minh trong bộ nguồn. `year-coverage.csv` và `markets.csv` giữ nguyên từng lượt cần kiểm tra, kể cả khi chưa thấy máy. Mỗi hàng trong `gaps.csv` là một vấn đề ở một cấp, nên một mẫu có thể xuất hiện nhiều lần. `decisions.csv` ghi chính xác một quyết định cho mỗi hàng nguồn duy nhất và giữ số lần xuất hiện.

### Đọc bằng chứng của R4

Các tài liệu bán hàng và hướng dẫn sử dụng được đối chiếu theo thị trường. Với trang hướng dẫn Xiaomi và POCO có liên kết tạm thời, bản lưu chỉ giữ tên tài liệu và liên kết công khai đã bỏ chuỗi truy vấn. Mã băm của bản trích xuất tính trên nội dung đã lưu. Năm liên kết dùng chung mã máy giữa hai thị trường nằm trong `pending-market-links.csv`. Chúng chưa được tính thành biến thể độc lập.

`os-updates.csv` ghi riêng thông báo nâng cấp Android và bảo trì của nhà mạng Nhật Bản. Mỗi dòng có mã máy, thị trường, nhà mạng, ngày và đường dẫn nguồn. Các thông báo chỉ xác nhận một phần thông tin phần mềm. Số lượng thông báo không được cộng vào số build ổn định. Dữ liệu gốc của R1 và R3 vẫn dùng được với khóa tương ứng.

## Cập nhật và khôi phục

Rà lại hàng tháng hoặc khi có dòng mới. Tạo kỳ mới cùng thư mục nguồn riêng. Lưu bằng chứng, ngày thu thập, vị trí trích dẫn và SHA-256. Duyệt theo từng thị trường, năm, hãng và nhà mạng. Chỉ đóng một hàng khi có chứng cứ về phạm vi. Thêm quan sát mới khi nguồn xác nhận đúng biến thể, phiên bản và từng trường. Chỉ dùng các trường cho phép trong schema. Chạy lại bộ kiểm thử, so hai gói và lưu biên bản .NET bên ngoài gói.

So với kỳ đã phát hành bằng `verify --bundle DIR --previous OLD --changes reasons.json --require-complete`. Mỗi lý do là một đối tượng có `id`, `reason` và `evidence_ids` trong một mảng JSON. Dùng ID do phép so sánh trả về. Không bỏ qua mẫu biến mất hoặc trạng thái xác minh bị mất. Kỳ đầu không có bản trước.

Chỉ sau khi đủ độ phủ và duyệt nguồn, `promote_bundle` mới sao chép vào `releases/<snapshot>`, kiểm hash, lưu `current.previous.json` và đổi nguyên tử `current.json`. Hàm `restore_pointer` kiểm lại bản trước, từ chối gói hỏng hoặc chưa đủ. Lần phát hành đầu có thể trở về trạng thái chưa có con trỏ. Kiểm thử khôi phục dùng thư mục tạm. Báo cáo và gói kiểm kê nằm ngoài hai kho ứng dụng.
