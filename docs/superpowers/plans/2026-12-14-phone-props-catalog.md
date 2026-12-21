# Phone Props Catalog Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Xây dựng danh mục mọi đời của từng dòng điện thoại Android Samsung, Google Pixel, Xiaomi (gồm Mi và Redmi) và POCO từ đời đầu đến hết **14/12/2026**, kèm bộ props có nguồn theo từng biến thể và danh sách cụ thể các mẫu còn thiếu.

**Architecture:** Chốt nguồn công khai, đối soát với hai kho hiện tại rồi tách bảng thiết bị khỏi bảng build. Python tạo gói dữ liệu ngoại tuyến và báo cáo. .NET đọc lại gói trong môi trường kiểm thử để phát hiện mất hàng, sai kiểu và chọn nhầm biến thể.

**Tech Stack:** Python 3.11+ với thư viện chuẩn, `unittest`, JSON UTF-8, CSV, PowerShell, .NET 10 trên Windows và xUnit sẵn có.

**Spec:** [Thiết kế, số liệu gốc, ma trận các dòng máy và tiêu chí nghiệm thu](../specs/2026-12-14-phone-props-catalog-design.md)

## Global Constraints

- Chỉ lập kế hoạch trong lần giao này. Các checkbox, lệnh và kết quả mong đợi bên dưới thuộc lần triển khai sau. Chạy lệnh từ thư mục gốc repo.
- Bao gồm điện thoại Android thương mại trên toàn cầu từ đời đầu đến hết **14/12/2026** tại từng thị trường, cả máy ngừng hỗ trợ, máy gập, bản theo vùng và nhà mạng. Dùng bốn nhóm báo cáo `samsung, google_pixel, xiaomi, poco`. Giữ Mi và Redmi dưới Xiaomi, POCO độc lập.
- Đích tối thiểu là một build ổn định có chứng cứ cho mỗi biến thể đã xác định. Không suy ra props từ tên dòng hoặc sao chép giữa các phiên bản. Beta không được tính là stable.
- Dữ liệu đầu vào có ngày và SHA-256. Không lưu định danh cá nhân, tài khoản, khóa hoặc token. Build và kiểm thử phải chạy ngoại tuyến từ bản nguồn đã khóa.
- Đọc hai kho đang có ở chế độ chỉ đọc. Không chạy lại `shared/catalogs/build_catalogs.py` lên thư mục thật. Không thay đổi `carriers.json`, ROM, cơ chế chứng thực, luồng áp dụng profile hay máy thật.
- Tách dữ liệu thử, báo cáo và nguồn thô khỏi `shared/catalogs/`. Không thêm phụ thuộc Python. Không đưa thay đổi đang dở của host hoặc ROM vào commit.

## Phạm vi bắt buộc theo năm

[Bảng kiểm 68 lượt theo nhánh và năm](../specs/2026-12-14-phone-props-coverage.csv) bắt đầu từ Samsung Galaxy I7500 (2009), Xiaomi Mi 1 (2011), Redmi / Hongmi (2013), Pixel và Pixel XL (2016), POCO F1 (2018). Cả năm nhánh kết thúc ngày 14/12/2026. Rà liên tục 18 năm Samsung, 16 năm Xiaomi/Mi, 14 năm Redmi, 11 năm Pixel và 9 năm POCO. Mỗi hàng phải có bằng chứng về tất cả các dòng và thế hệ trong năm đó. Không dùng một máy đại diện để kết luận đã đủ một dòng.

**Điều kiện chốt cuối kỳ.** Tách `cutoff_date=2026-12-14` khỏi ngày cập nhật của từng nguồn. Google Play đang ở 13/12. Phải rà phần chênh lệch qua hãng và nhà mạng cho từng thị trường đến hết 14/12. Chỉ phát hành báo cáo tiến độ trong khi ngày chốt còn đang diễn ra hoặc còn thị trường chưa đối soát. Xem [cách xác định ngày bán và nguồn từng mốc](../specs/2026-12-14-phone-props-catalog-design.md#mốc-đầu-các-đời-ở-giữa-và-ngày-cuối).

## Review Focus

1. Nhãn Xiaomi/Redmi có tên POCO, máy đổi tên và hai máy chung tên mã có thể bị đếm hai lần hoặc nhập nhầm. Khóa bằng bài kiểm thử ở công việc 2.
2. Tên trống, máy tính bảng có chữ Pixel/POCO và điện thoại nội địa không có trên Google Play dễ bị loại nhầm. Kiểm tra ở công việc 1, 2 và 5.
3. Một model có nhiều thị trường, nhánh nhà mạng hoặc nhiều build cùng Android dễ bị gộp. Kiểm tra ở công việc 2, 3 và 6.
4. Bản beta, dữ liệu suy đoán hoặc hai nguồn trái nhau có thể làm tăng giả độ phủ. Kiểm tra ở công việc 3 và 4.
5. Bản cập nhật mất dòng, lệch hash hoặc có hãng với mẫu số rỗng vẫn có thể cho kết quả tưởng như đầy đủ. Kiểm tra ở công việc 4, 6 và 7.

---

## Thứ tự giao việc

| Mốc | Công việc | Đầu ra để duyệt |
|---|---|---|
| A · Chốt phạm vi | 1 → 2 | Danh mục ứng viên có lý do giữ, loại, chờ duyệt. Đối chiếu được mọi hàng nguồn. |
| B · Build thử | 3 → 4 | Một gói nhỏ chạy lại được, có ca hợp lệ, beta, trùng và thiếu. |
| C · Phủ dữ liệu | 5 theo bốn nhánh song song sau B | Bốn báo cáo theo hãng, mỗi báo cáo đi đến từng dòng, mẫu và biến thể. |
| D · Đọc chéo | 6 có thể chạy song song với 5 | .NET đọc đủ gói thử và chọn đúng bản theo khóa. |
| E · Phát hành | 7 sau 5 và 6 | Gói có phiên bản, kết quả kiểm tra độc lập, danh sách còn thiếu và bản trước có thể phục hồi. |

**Tệp đối chiếu ban đầu.** Bảng cục bộ `out/phone-props-cutoff-20261214/doi-chieu-4407.csv` giữ bốn cột nguồn của [Google Play ngày 13/12](https://storage.googleapis.com/play_public/supported_devices.html). Hai cột `local_name_rows` và `audited_name_rows` đếm hàng khớp tên sau khi chuẩn hóa hoa thường, khoảng trắng, tiền tố Google và các nhãn Mi, Redmi, POCO. Không cộng hai cột này để tính độ phủ. Nhãn `review_reason` giúp ưu tiên kiểm tra 47 tên trống, 3 trường hợp đổi nhãn và các thiết bị có thể không phải điện thoại. Bảng này chưa chứa máy chỉ xuất hiện trong tài liệu hãng.

**Điểm bắt đầu.** Kho tổng có 2.000 hàng thuộc bốn nhãn, còn kho kiểm định có 35 hàng Xiaomi và 6 Pixel (5 OTA, 1 beta) theo bản chụp 10:07 ngày 14/12/2026. Ưu tiên Samsung và POCO khi thu thập chứng cứ mới vì hai hãng đang có 0 hàng trong kho kiểm định. Làm thử với Pixel trước vì có thể đối chiếu trực tiếp 38 tên điện thoại của bản CSV ngày 13/12/2026. Dùng Xiaomi để thử bài toán nhiều build cùng mã. Chưa thể ước lượng thời gian phủ toàn cầu từ số hàng thô. Sau mốc B, đo số biến thể xử lý được mỗi ngày theo hãng và tách thời gian chờ chứng cứ ra khỏi thời gian viết công cụ.

## Bản đồ tệp dự kiến

| Đường dẫn từ gốc repo | Trách nhiệm |
|---|---|
| `tools/profile-builder/phone_catalog/sources.py` | Đọc và xác minh bản chụp nguồn, tạo hàng ứng viên |
| `tools/profile-builder/phone_catalog/inventory.py` | Gán dòng, mẫu, biến thể, quyết định duyệt và bí danh |
| `tools/profile-builder/phone_catalog/props.py` | Kiểm tra từng trường, kênh phát hành, trùng và xung đột |
| `tools/profile-builder/phone_catalog/coverage.py`, `bundle.py` | Thống kê, xuất gói, đối chiếu kỳ cũ và xác minh SHA-256 |
| `tools/profile-builder/build_phone_catalog.py` | Điểm chạy lệnh `inventory`, `build`, `verify` |
| `shared/phone-catalog/` | Quy tắc, bảng API, quyết định đã duyệt và nguồn công khai chia theo hãng |
| `shared/schema/phone-props-catalog-v1.schema.json` | Hợp đồng gói dữ liệu, tách khỏi schema `ProfileV1` của một phiên làm việc |
| `tools/profile-builder/tests/`, `host/DarkLor.Tests/PhonePropsCatalogTests.cs` | Kiểm thử Python và đối chiếu .NET |
| `inputs/phone-catalog/<snapshot>/`, `out/phone-catalog/<snapshot>/` | Nguồn cục bộ và kết quả đã build, hai thư mục được Git bỏ qua |

Các tên đường dẫn chứa `<snapshot>` dùng ngày chốt và số lần sửa, ví dụ `2026-12-14-r1`. Tệp nguồn công khai được phép lưu trong Git chỉ gồm mô tả, liên kết, bản băm và giá trị đã duyệt. Giữ bản chụp còn lại trong kho lưu trữ nội bộ theo bản băm để có thể chạy lại sau khi trang nguồn thay đổi.

### Task 1: Khóa nguồn và tái lập số liệu gốc

**Files** — Tạo `tools/profile-builder/phone_catalog/__init__.py`, `tools/profile-builder/phone_catalog/sources.py`, `tools/profile-builder/build_phone_catalog.py`, `tools/profile-builder/tests/test_phone_sources.py` và `shared/phone-catalog/sources.lock.json`. Đọc `shared/catalogs/{device-profiles,audited-profiles}.json`.

**Interfaces** — `read_sources(lock: Path, root: Path) -> list[dict]` và `source_counts(rows: list[dict]) -> dict`. Mỗi hàng có `source_id, row_id, raw, occurrences`. Bản khóa chứa `snapshot, cutoff_date, sources[]` với `id, kind, path, url, captured_on, sha256` cho CSV, tài liệu hãng, bảng duyệt và hai tệp JSON. Đường dẫn nguồn tương đối với `root`, không cho thoát khỏi thư mục đó.

- [ ] **1.1** Viết test `test_utf16_and_blank_name` với CSV UTF-16 BOM, một tên trống và một tên có dấu phẩy. Thêm `test_reject_changed_bytes` và `test_row_id_survives_reorder`. Dùng các khẳng định sau trong các test tương ứng.

```python
self.assertEqual([r["raw"]["Marketing Name"] for r in rows], ["", "Example, Pro"])
with self.assertRaisesRegex(ValueError, "sha256"):
    read_sources(lock, changed_root)
self.assertEqual(sorted(ids_before), sorted(ids_after))
```

- [ ] **1.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_sources.py" -v`. Lần đầu phải lỗi do thiếu hàm. Đặt thư mục `tools/profile-builder` trên đường dẫn import của test theo cách của `test_profile_builder.py`.
- [ ] **1.3** Cài đặt hai hàm trong `sources.py`. Kiểm SHA-256 trước khi phân tích, đọc bằng `csv.DictReader`, xác nhận bốn cột `Retail Branding, Marketing Name, Device, Model`. Đọc JSON toàn bộ, chỉ lấy trường danh mục được cho phép. Tạo `row_id` theo thiết kế. Không dùng chỉ số dòng. Tách sáu nhãn chính và hàng có bí danh đáng xem xét ngoài sáu nhãn thành hai nhóm nguồn, báo cáo riêng để giữ mốc 4.407.
- [ ] **1.4** Cài lệnh `inventory --lock PATH --root DIR --out DIR` ghi `candidates.json` và `source-counts.json`. Khóa [CSV nguồn](https://storage.googleapis.com/play_public/supported_devices.csv) và hai bản sao JSON theo ngày. Nếu nguồn bổ sung thay đổi hash, tăng số lần sửa và giữ ngày chốt 14/12/2026 cho lần đối soát này. Chạy lại 1.2, yêu cầu PASS.
- [ ] **1.5** Với đúng ảnh chụp trong thiết kế, kiểm 55.097 hàng CSV, 4.407 ứng viên theo nhãn, 47 hàng Samsung trống tên, 4.112 hàng kho tổng và 41 hàng kho kiểm định. Lệch bất kỳ số nào phải báo chênh lệch trước khi tiếp tục. Commit riêng các tệp theo dõi của bước này với nội dung `test(catalog): pin phone inventory sources and baseline`.

### Task 2: Chuẩn hóa danh mục và xác định biến thể

**Files** — Tạo `tools/profile-builder/phone_catalog/inventory.py`, `tools/profile-builder/tests/test_phone_inventory.py`, `shared/phone-catalog/aliases.json` và `shared/phone-catalog/markets.json`. Sửa lệnh `inventory` trong `tools/profile-builder/build_phone_catalog.py`.

**Interfaces** — `resolve_inventory(rows: list[dict], aliases: dict, markets: list[dict], decisions: list[dict]) -> dict` trả `families, generations, phones, variants, decisions, markets` dạng mảng. Quyết định có `row_id, action, reason, evidence_ids, phone_id, variant_ids`. Dùng quan hệ nhiều nguồn đến một mẫu, không nối mờ tự động.

- [ ] **2.1** Viết `test_rebrand_and_non_phone`, `test_missing_name_and_oem_only`, `test_shared_market_and_carrier_split` cùng `test_alias_does_not_rename_variant` và `test_sale_cutoff_by_market`. Các fixture có cả POCO F5 mang nhãn Redmi, POCO Pad, Pixel Tablet, máy chỉ có tài liệu hãng, hai nước dùng chung bản và một bản nhà mạng.

```python
self.assertEqual((f5["group"], f5["raw_brand"]), ("poco", "Redmi"))
self.assertEqual([pad["action"], tablet["action"], blank["action"]], ["exclude", "exclude", "review"])
self.assertIn(oem_only["phone_id"], phone_ids)
self.assertEqual((len(variants), sorted(shared["markets"])), (2, ["DE", "FR"]))
self.assertEqual(before_rename["variant_id"], after_rename["variant_id"])
self.assertEqual(sale_decisions, ["include", "exclude", "review", "review", "include"])
```

- [ ] **2.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_inventory.py" -v`, xác nhận thiếu `resolve_inventory`.
- [ ] **2.3** Cài hàm theo quy tắc chốt phạm vi trong thiết kế. Chuẩn hóa Unicode NFKC, khoảng trắng và hoa thường chỉ để tìm ứng viên. Ưu tiên quyết định có nguồn, rồi bí danh đã duyệt. Không có quyết định rõ thì `review`. Bảo toàn mã gốc, không dùng tên mã nội bộ làm khóa duy nhất. Không ép ánh xạ những biến thể chưa rõ vào vùng global.
- [ ] **2.4** Kiểm ngày bán theo từng thị trường bằng `sale_action(first: str | None, last: str | None, cutoff: str, preorder_only: bool) -> str` trong `inventory.py`. Kiểm năm trường hợp theo thứ tự trong 2.1 gồm bán ngày 14/12, chỉ bán từ 15/12, chỉ đặt trước, chỉ biết tháng 12/2026 và chỉ biết năm 2011. Dùng ngày ISO. `last` là ngày muộn nhất có thể của lần bán đầu, không phải ngày ngừng bán. Khoảng vắt qua ngày chốt phải đưa vào `review`. Lưu bằng chứng và độ chính xác của ngày.
- [ ] **2.5** Cho `inventory` ghi thêm `inventory.json` và `review.csv`. Kiểm tổng số lần xuất hiện bằng tổng `include + exclude + review`, mọi mã tham chiếu tồn tại, các nhóm thị trường trống vẫn có hàng chờ. Chạy lại 2.2 và 1.2, yêu cầu PASS. Commit `feat(catalog): reconcile vendors, aliases and regional variants`.

### Task 3: Build và kiểm tra props theo nguồn

**Files** — Tạo `tools/profile-builder/phone_catalog/props.py`, `shared/phone-catalog/android-apis.json`, `shared/schema/phone-props-catalog-v1.schema.json` và `tools/profile-builder/tests/test_phone_props.py`.

**Interfaces** — `validate_builds(inventory: dict, observations: list[dict], evidence: dict, api_levels: dict) -> dict` trả `stable, beta, partial, conflicts`. Mỗi quan sát có `variant_id, channel, props, field_sources, released_on, release_evidence_ids`. `field_sources` ánh xạ tên trường sang danh sách ID nguồn. Nguồn phải nằm trong bản khóa và liên kết đúng variant/build. Mỗi build hợp lệ mang `build_key` dưới dạng mảng bốn chuỗi theo thiết kế.

- [ ] **3.1** Viết `test_beta_and_unproven_stable`, `test_distinct_builds_and_conflict`, `test_reject_invalid_fields` và `test_no_cross_variant_merge`. Dùng dữ liệu giả có nhãn fixture, không dùng bản ghi thật làm kết quả mong đợi.

```python
self.assertEqual((len(result["stable"]), len(result["beta"])), (0, 1))
self.assertIn("release_unverified", result["partial"][0]["reasons"])
self.assertEqual(len(same_android_two_builds["stable"]), 2)
self.assertEqual((len(disputed["stable"]), len(disputed["conflicts"])), (0, 1))
self.assertTrue({"api_mismatch", "invalid_date", "unknown_field"} <= error_codes)
self.assertEqual(len(unrelated_partial_rows["stable"]), 0)
self.assertEqual(len(build_released_2026_12_15["stable"]), 0)
```

- [ ] **3.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_props.py" -v`. Xác nhận lỗi thiếu hàm.
- [ ] **3.3** Định nghĩa JSON Schema Draft 2020-12 cho `schema_version=1, snapshot, inventory, stable, beta, evidence`. Cấm trường ngoài danh sách. Khai báo đúng kiểu cho mười thuộc tính bắt buộc trong thiết kế, `sdk` là số nguyên dương, các trường còn lại là chuỗi không rỗng. Trường bổ sung không biết dùng null. Dùng bảng [Android API](https://developer.android.com/tools/releases/platforms) hỗ trợ nhiều API cho một tên bản phát hành, ví dụ Android 12/12L. Ghi nguồn cho các đời cũ.
- [ ] **3.4** Cài `validate_builds` với kiểm tra kiểu, ngày và chứng cứ. Trường nhạy cảm hoặc ngoài danh sách chặn nhập, chỉ báo mã lỗi và ID nguồn. Kiểm tra thiếu bắt buộc trước khi tạo khóa. Loại khỏi kỳ mọi build phát hành sau 14/12/2026, giữ bản chưa rõ thời điểm ở trạng thái `partial`. Hợp nhất các quan sát tương thích trên đúng khóa, gộp nguồn và cách ly cả nhóm nếu có hai giá trị khác nhau cho cùng trường. Không dùng dữ liệu mặc định của bộ sinh cũ. Kiểm tra danh sách trường và kiểu Python khớp schema bằng test.
- [ ] **3.5** Thêm ca `2026-02-29`, `first_api_level > sdk`, giá trị nhạy cảm không được xuất hiện trong log và thiếu chứng cứ thương mại cho bản cũ. Chạy lại 3.2, yêu cầu PASS. Commit `feat(catalog): validate sourced phone properties and release channels`.

### Task 4: Đo độ phủ và tạo gói thử có thể tái lập

**Files** — Tạo `tools/profile-builder/phone_catalog/coverage.py`, `tools/profile-builder/phone_catalog/bundle.py`, `tools/profile-builder/tests/test_phone_bundle.py` và `tools/profile-builder/tests/fixtures/phone-catalog/`. Sửa `tools/profile-builder/build_phone_catalog.py`.

**Interfaces** — `measure(inventory: dict, builds: dict) -> dict` trả `groups, years, families, generations, phones, variants, gaps, blockers, complete`. `write_bundle(out: Path, catalog: dict, report: dict, lock: dict) -> Path` trả đường dẫn `manifest.json`. `verify_bundle(folder: Path) -> list[str]` trả danh sách lỗi, rỗng khi đạt. Lệnh `build` gọi lần lượt công việc 1–4.

- [ ] **4.1** Viết `test_multiple_builds_count_once`, `test_unknown_variant_and_empty_brand_block_completion`, `test_deterministic_bytes` cùng `test_corrupt_bundle`, `test_missing_middle_generation`, `test_missing_year` và `test_last_day_not_reviewed`. Bộ thử gồm một mẫu có hai biến thể, hai stable cho biến thể đầu, một beta cho biến thể sau và một mẫu chưa xác định biến thể.

```python
self.assertEqual((group["verified_phones"], group["phones"]), (0, 2))
self.assertFalse(missing_middle_generation["complete"])
self.assertIn("cutoff_pending", unchecked_last_day["blockers"])
self.assertFalse(missing_year["complete"])
self.assertEqual((group["verified_variants"], group["variants"]), (1, 2))
self.assertIsNone(empty_group["variant_ratio"])
self.assertFalse(report["complete"])
self.assertEqual(first_manifest.read_bytes(), reordered_manifest.read_bytes())
self.assertIn("hash_mismatch:catalog.json", verify_bundle(corrupted))
```

- [ ] **4.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_bundle.py" -v`. Xác nhận thiếu mô-đun hoặc hàm.
- [ ] **4.3** Tính đúng sáu chỉ số và thứ tự trạng thái trong thiết kế. Dùng tập ID riêng cho tử số, giữ mọi mẫu đã xác nhận trong mẫu số, kể cả chưa có biến thể. Tách kết quả theo nhóm, nhánh, năm, dòng, thế hệ, mẫu và thị trường. Chỉ cộng mẫu vào `verified_phones` khi bản đồ biến thể đã chốt, có ít nhất một biến thể và tất cả biến thể đã xác minh. Áp dụng tương tự khi cộng thế hệ và dòng. Không cộng chồng biến thể thuộc nhiều nước khi tính tổng.
- [ ] **4.4** Xuất `catalog.json`, `coverage.json`, `year-coverage.csv`, `gaps.csv`, `decisions.csv` và `manifest.json`. Mỗi khoảng trống có hãng, năm, dòng, thế hệ, mẫu, mã biến thể nếu đã biết, thị trường, trạng thái, lý do, trường thiếu và nguồn cần bổ sung. Manifest chứa phiên bản schema, `cutoff_date`, kỳ nguồn, SHA-256 bản khóa, số hàng từng tập và SHA-256 byte của từng tệp trừ chính nó. JSON UTF-8 không BOM, khóa sắp thứ tự, mảng sắp theo ID, CSV UTF-8 có tiêu đề, xuống dòng LF. Không đưa giờ chạy vào phần được băm. Chỉ so byte khi dùng cùng bản khóa.
- [ ] **4.5** Cài `build --lock PATH --root DIR --out DIR` và `verify --bundle DIR [--require-complete]`. Nạp bảng quy tắc, thị trường, quyết định và nguồn props từ đường dẫn tương đối trong bản khóa. Không đọc ngầm mạng hoặc kho sống. Tạo gói trong thư mục tạm, kiểm lại bằng `verify_bundle`, đổi tên sang đích mới khi thành công. Từ chối đích đã có dữ liệu. Mã 0 là gói hợp lệ, 1 là lỗi dữ liệu hoặc hash, 2 là gói hợp lệ nhưng thiếu độ phủ khi yêu cầu đầy đủ.
- [ ] **4.6** Chạy lại 4.2 và lệnh dưới đây. Mong đợi gói thử hợp lệ, `complete=false`, lệnh cuối trả 2. Commit `feat(catalog): report coverage and emit deterministic QA bundles`.

```powershell
$cli = 'tools/profile-builder/build_phone_catalog.py'
$fixture = 'tools/profile-builder/tests/fixtures/phone-catalog'
$trial = Join-Path 'out/phone-catalog' ([guid]::NewGuid().ToString('N'))
python -B $cli build --lock "$fixture/sources.lock.json" --root $fixture --out $trial
python -B $cli verify --bundle $trial
python -B $cli verify --bundle $trial --require-complete
```

### Task 5: Kiểm kê và build đủ từng hãng

**Files** — Tạo `shared/phone-catalog/vendors/{samsung,google_pixel,xiaomi,poco}/`, mỗi thư mục có `decisions.json`, `phones.json`, `variants.json`, `evidence.json`, `observations.json`. Tạo `tools/profile-builder/tests/test_phone_vendors.py`. Tạo `shared/phone-catalog/year-review.csv` từ bảng kiểm 68 hàng. Cập nhật `shared/phone-catalog/{markets.json,aliases.json,sources.lock.json}` bởi một người tổng hợp sau mỗi đợt.

**Interfaces** — Dùng các kiểu hàng ở công việc 1–3. `phones.json` ghi `group, branch, family_id, generation_id, phone_id, market_name, aliases, related_phone_ids`. `variants.json` ghi `variant_id, phone_id, model, hardware_revision, region_branch, carrier_branch, markets, sale_windows, evidence_ids`. Mỗi phần tử của `sale_windows` lưu thị trường, khoảng ngày bán đầu, độ chính xác và bằng chứng. Mỗi nguồn chứng cứ có `id, kind, url, captured_on, sha256, locator`, cùng danh sách mã và phiên bản mà nguồn xác nhận. Đưa bản sao chính xác các bảng theo dõi vào cây nguồn cục bộ, kiểm hash theo bản khóa. Mỗi hãng có một người ghi tệp riêng.

- [ ] **5.1** Tạo `test_vendor_regressions` cho từng tình huống trong bảng dưới bằng mẫu nhỏ. Thêm `test_snapshot_accounting` chạy trên bản chụp đầy đủ khi đặt `PHONE_CATALOG_ROOT`. Các so sánh số cố định chỉ áp dụng cho đúng hash trong thiết kế.

```python
self.assertEqual(set(groups), {"samsung", "google_pixel", "xiaomi", "poco"})
self.assertEqual((len(pixel_names), len(pixel_names - local_names)), (38, 9))
self.assertEqual(raw_samsung_without_name, 47)
self.assertEqual(sum(decision_occurrences.values()), candidate_occurrences)
self.assertEqual(unlinked_source_rows, [])
self.assertEqual(years_by_branch, {"samsung": 18, "pixel": 11, "xiaomi_mi": 16, "redmi": 14, "poco": 9})
self.assertEqual(len(distinct_branch_years), 68)
self.assertEqual(sum(us_pixel_reference_counts), 38)
```

- [ ] **5.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_vendors.py" -v`, xác nhận dữ liệu hãng chưa đủ. Không coi test bỏ qua do thiếu bản chụp là bằng chứng đủ dữ liệu.
- [ ] **5.3** Lập sổ thị trường và nguồn theo thiết kế. Với mỗi nhóm, hợp nhất danh sách Google Play, tài liệu hãng hiện hành, tài liệu lưu trữ, nhà mạng và mẫu chỉ có trong kho cũ. Lưu quyết định từng hàng. Chạy thử ít nhất một mẫu từ mỗi nhóm, có một máy đổi tên, một máy gập, một mã nhiều thị trường và một máy ngừng hỗ trợ. Nếu chưa có bằng chứng thì ghi đúng trạng thái thiếu.
- [ ] **5.4** Với từng hàng trong `year-review.csv`, đối chiếu danh sách đời máy năm đó từ tài liệu hãng, tài liệu lưu trữ và biến thể nhà mạng. Kiểm cả năm đầu, năm giữa và năm 2026. Giữ `pending` nếu chưa đủ chứng cứ. Chỉ chuyển sang `reviewed` khi có nguồn và danh sách mẫu, hoặc `no_release` nếu có bằng chứng năm không có máy mới. So đủ tập cặp (nhánh, năm), không chỉ số lượng. Đọc bảng đã khóa vào `inventory["years"]` trước khi gọi `measure`. Ghi `reviewed_through` theo từng thị trường trong `markets.json`. Bất kỳ khoảng thời gian trống nào đều chặn hoàn tất.
- [ ] **5.5** Sau khi bộ thử đạt, triển khai bốn nhánh dữ liệu dưới đây. Trong từng nhánh, mở rộng đến **tất cả** các họ máy ở ma trận thiết kế và mọi dòng phát hiện thêm. Lặp theo từng dòng đến khi không còn mục thiếu hoặc có danh sách nguồn cụ thể chưa tìm được.

| Nhánh | Điểm vào và kiểm tra bắt buộc | Điều kiện đóng nhánh |
|---|---|---|
| Google Pixel | Rà 9 tên lệch trước, sau đó 29 tên đã khớp và hàng từ hãng. Đối chiếu Pixel đời đầu, 4a/4a (5G), a, XL, Pro và Fold. Giữ Pixel 7 beta riêng. | Mọi điện thoại đã được phân loại. Không có Watch, Tablet, Slate, Pixel C hoặc Pixelbook trong danh mục điện thoại. |
| Samsung | Bắt đầu từ I7500, rà cả Galaxy, W và bản nhà mạng. Kiểm thủ công 47 tên trống. Tách cùng tên khác phần cứng, 4G/5G và nhánh firmware. | Đối chiếu cả A08, A18, W27. Từng mã được giữ, loại có căn cứ hoặc báo thiếu. Không bỏ máy cũ chỉ vì mã không bắt đầu bằng SM. |
| POCO | Bắt đầu với F1, F5, M5s nằm dưới nhãn khác. Rà toàn bộ F/X/M/C, cả POCOPHONE và các biến thể vùng. | Giữ nhãn gốc. Một mẫu POCO đổi tên chỉ tính trong nhóm POCO. Không nhận POCO Pad. |
| Xiaomi | Rà từ Mi 1 và Hongmi, tách Xiaomi/Mi/Redmi, xét 735 hàng Redmi, 6 hàng mang tên POCO, 16 hàng K30 và 35 hàng kho kiểm định. Rà cả dòng nội địa. | Không gộp K30 chỉ theo tên, không tính trùng POCO. Báo riêng nhánh Mi, Redmi và thị trường còn thiếu. |

- [ ] **5.6** Với từng biến thể, tìm bằng chứng bản ổn định từ hãng hoặc nhà mạng, đối chiếu mã và phạm vi, nhập các giá trị có nguồn cùng vị trí trích dẫn. Chạy `validate_builds` và đối chiếu nguồn của từng mẫu và biến thể, rà thủ công toàn bộ xung đột, bí danh và ca nhiều thị trường. Không tự loại máy thiếu nguồn để đóng nhánh.
- [ ] **5.7** Chạy lại 5.2 với `$env:PHONE_CATALOG_ROOT` trỏ đến bản chụp đã khóa, sau đó build như công việc 7. Yêu cầu không có hàng bị bỏ quên và không bỏ qua bài test bản chụp. Commit dữ liệu riêng theo từng hãng, sau đó commit bản khóa tổng hợp. Báo cáo tiến độ được phép còn thiếu. Chỉ đánh dấu hoàn tất độ phủ khi công việc 7 đạt.

### Task 6: Xác minh gói bằng .NET, kiểm tra chọn đúng biến thể

**Files** — Tạo `host/DarkLor.Tests/PhonePropsCatalogTests.cs`, `host/DarkLor.Tests/PhonePropsBundleReader.cs` và gói nhỏ `tools/profile-builder/tests/fixtures/phone-catalog-expected/`. Tham chiếu chỉ đọc `host/DarkLor.Core/Catalog/CatalogRepository.cs`. Không thay tệp catalog mặc định trong ứng dụng.

**Interfaces** — Trong dự án test, `PhonePropsBundleReader.Read(string directory) -> JsonDocument` xác minh byte và số hàng trước khi trả dữ liệu. `FindBuild(JsonElement catalog, string variantId, string channel, string buildId, string incremental) -> JsonElement` yêu cầu đúng một hàng. Đọc thông qua `System.Text.Json`, giữ nguyên trường nguồn. Bài kiểm thử nhận đường dẫn gói qua `PHONE_CATALOG_BUNDLE`, mặc định dùng gói thử đã chốt.

- [ ] **6.1** Viết `ReadsAllRowsAndEvidence`, `SameModelDifferentBuildsStayDistinct`, `RejectsWrongCountOrHash` và `UnknownVariantThrows`. Sửa cả manifest trong ca kiểm số lượng để phân biệt lỗi số hàng với lỗi hash.

```csharp
Assert.Equal(expectedCount, catalog.GetProperty("stable").GetArrayLength());
Assert.Equal(expectedKey, selected.GetProperty("build_key").EnumerateArray().Select(x => x.GetString()).ToArray());
Assert.Throws<InvalidDataException>(() => PhonePropsBundleReader.Read(tamperedDir));
Assert.Throws<KeyNotFoundException>(() => PhonePropsBundleReader.FindBuild(catalog, "absent", "stable", "B", "1"));
```

- [ ] **6.2** Chạy lệnh sau. Lần đầu phải lỗi thiếu lớp đọc gói.

```powershell
dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj --filter "FullyQualifiedName~PhonePropsCatalogTests|FullyQualifiedName~CatalogFilter_SupportsEditableMultiBrand_PartialModel_AndMultiOs|FullyQualifiedName~VietnameseImeFilters"
```

- [ ] **6.3** Cài hai hàm trong lớp đọc thử. So SHA-256 trên byte tệp gốc, kiểm phiên bản, kiểu, số hàng, tập khóa, liên kết nguồn và trường bắt buộc. So khóa theo từng phần tử, không phụ thuộc định dạng khoảng trắng JSON. Lỗi hoặc trùng phải báo rõ, không bỏ hàng âm thầm. Không dùng tìm kiếm chứa chuỗi để xác định phiên bản chính xác.
- [ ] **6.4** Chạy lại 6.2 trên gói thử và gói thực. Với gói thực, lấy số hàng từ manifest và đối chiếu khóa độc lập theo ID trong danh mục, các ca có khóa fixture cố định vẫn dùng gói thử. Yêu cầu PASS và giữ nguyên hành vi tìm kiếm tiếng Việt hiện có. Commit `test(host): verify offline phone catalog round trips`.

### Task 7: Phát hành theo kỳ, kiểm tra hồi quy và phục hồi

**Files** — Sửa `tools/profile-builder/phone_catalog/bundle.py` và `tools/profile-builder/build_phone_catalog.py`. Tạo `tools/profile-builder/tests/test_phone_release.py` và `docs/phone-catalog-release.md`.

**Interfaces** — `compare_releases(previous: Path, current: Path) -> dict` trả `added, removed, changed, lost_verified, unexplained` theo ID. Thêm `verify --previous DIR --changes PATH`, `promote_bundle(folder: Path, pointer: Path, previous: Path | None, changes: Path | None) -> None` và `restore_pointer(pointer: Path) -> None` trong `bundle.py`. Biên bản lý do có `id, reason, evidence_ids`. Tệp con trỏ `out/phone-catalog/current.json` chỉ chứa `snapshot, manifest_sha256` của gói đã duyệt tại `out/phone-catalog/releases/<snapshot>/`.

- [ ] **7.1** Viết `test_no_silent_loss`, `test_incomplete_release_cannot_promote`, `test_restore_previous_pointer` và `test_same_inputs_same_hash`. Dùng thư mục tạm cho toàn bộ phép thử.

```python
self.assertIn(removed_id, delta["unexplained"])
self.assertEqual(incomplete_exit_code, 2)
self.assertEqual(pointer_after_failed_publish, pointer_before)
self.assertEqual(restored_manifest_sha256, previous_manifest_sha256)
self.assertEqual(manifest_a.read_bytes(), manifest_b.read_bytes())
```

- [ ] **7.2** Chạy `python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_release.py" -v`, xác nhận chưa có bước so sánh kỳ và phục hồi.
- [ ] **7.3** Thêm so sánh với kỳ trước, ghi chênh lệch bên ngoài gói. Chặn chuyển bản nếu biến thể mất khỏi danh mục hoặc mất trạng thái xác minh mà không có lý do đã duyệt. Kỳ đầu ghi rõ chưa có kỳ trước. Chỉ đổi con trỏ nguyên tử sau khi xác minh gói, đối chiếu .NET và kiểm đủ toàn bộ điều kiện trong thiết kế. Trước khi đổi, sao lưu con trỏ cũ vào `current.previous.json`, sao chép gói đã duyệt đến thư mục phát hành mới theo kỳ và kiểm lại hash. Không ghi đè gói cùng kỳ. Phục hồi bằng cách kiểm hash gói trước rồi thay lại con trỏ. Nếu là lần đầu, phục hồi về trạng thái chưa có con trỏ.
- [ ] **7.4** Chạy nhóm lệnh dưới đây với bộ nguồn đã khóa trên PowerShell 7.3 trở lên. Trong lần chạy lại, dùng thư mục đích mới. Bất kỳ mã lỗi bất ngờ nào cũng dừng bước phát hành.

```powershell
$cli = 'tools/profile-builder/build_phone_catalog.py'
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$lock = 'shared/phone-catalog/sources.lock.json'
$period = (Get-Content -Raw -LiteralPath $lock | ConvertFrom-Json).snapshot
$env:PHONE_CATALOG_ROOT = "inputs/phone-catalog/$period"
$run = Join-Path 'out/phone-catalog' ([guid]::NewGuid().ToString('N'))
$env:PHONE_CATALOG_BUNDLE = "$run/a"
python -B -m unittest discover -s tools/profile-builder/tests -p "test_phone_*.py" -v
python -B $cli inventory --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/inventory"
python -B $cli build --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/a"
python -B $cli build --lock $lock --root $env:PHONE_CATALOG_ROOT --out "$run/b"
if ((Get-FileHash "$run/a/manifest.json").Hash -ne (Get-FileHash "$run/b/manifest.json").Hash) { throw 'manifest mismatch' }
python -B $cli verify --bundle "$run/a"
dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj --filter "FullyQualifiedName~PhonePropsCatalogTests|FullyQualifiedName~CatalogFilter_SupportsEditableMultiBrand_PartialModel_AndMultiOs|FullyQualifiedName~VietnameseImeFilters"
$PSNativeCommandUseErrorActionPreference = $false
python -B $cli verify --bundle "$run/a" --require-complete
$coverageExit = $LASTEXITCODE
if ($coverageExit -notin 0,2) { throw "verification failed ($coverageExit)" }
Write-Output "coverage exit = $coverageExit"
```

- [ ] **7.5** Kết quả mong đợi là tất cả các test PASS, không bỏ qua test dữ liệu thật, hai manifest giống nhau và `verify` trả 0. Nếu chỉ lệnh cuối trả 2, giao `coverage.json` và `gaps.csv` theo hãng, giữ nguyên bản đã phát hành. Từ kỳ thứ hai, chạy thêm `verify --bundle DIR --previous PREVIOUS_DIR --changes CHANGES_JSON --require-complete` với các đường dẫn thực trong biên bản kỳ đó.
- [ ] **7.6** Diễn tập phục hồi trên bản sao và xác nhận lại hash bản cũ. Ghi quy trình cập nhật theo tháng hoặc khi có dòng mới, cách lưu nguồn, duyệt thay đổi và kết quả phục hồi. Commit `chore(catalog): gate releases on coverage and reproducibility`.

## Quyết định giao bản

- **Báo cáo tiến độ** được giao ngay khi nguồn đã đối soát, gói hợp lệ và có danh sách thiếu. Đính kèm từng tỷ lệ dạng `đã xác minh / tổng` theo hãng, dòng và biến thể.
- **Hoàn tất đến hết 14/12/2026** chỉ khi cả bốn nhóm đã rà liên tục toàn bộ 68 lượt theo nhánh và năm, từng dòng đủ mọi thế hệ và mẫu, toàn bộ biến thể có bản ổn định trong kỳ, các nguồn và thị trường đã rà đủ, không còn xung đột, chưa rõ hoặc mất hàng ngoài dự kiến. Không dùng tổng số bản ghi thay cho độ phủ.
