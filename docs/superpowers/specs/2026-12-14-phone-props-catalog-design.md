# Thiết kế danh mục props điện thoại Android cho bốn hãng

**Ngày chốt phạm vi** 14/12/2026 · **Trạng thái** Đã chốt phạm vi, đang lập danh mục · [Kế hoạch công việc](../plans/2026-12-14-phone-props-catalog.md) · [Bảng kiểm từng năm](2026-12-14-phone-props-coverage.csv)

## Kết quả cần đạt

Khi tra một dòng điện thoại, người kiểm thử phải biết từng mẫu đã bán ở thị trường nào, biến thể nào đã có bộ thuộc tính Android (props) ổn định kèm nguồn và trường nào còn thiếu. Ví dụ, có một bản Pixel 7 beta vẫn để Pixel 7 trong danh sách cần bổ sung bản ổn định. Mười bản cập nhật của cùng một biến thể chỉ đóng góp một lần vào độ phủ biến thể.

Phạm vi bắt buộc là **mọi dòng, mọi đời và mọi mẫu điện thoại Android thương mại** của Samsung, Google Pixel, Xiaomi và POCO trên toàn cầu, từ đời đầu tiên của từng nhánh đến **hết 14/12/2026**, kể cả tất cả các đời ở giữa. Bao gồm máy ngừng hỗ trợ, máy gập, bản nội địa, bản theo vùng và nhà mạng. Xiaomi bao gồm Mi và Redmi, có thống kê riêng từng nhánh. POCO đứng riêng kể cả khi hãng sản xuất là Xiaomi. Mục tiêu tối thiểu là một build ổn định có chứng cứ cho mỗi biến thể đã xác định. Giữ thêm các build có nguồn, không bắt buộc sưu tầm mọi bản cập nhật lịch sử.

Loại máy tính bảng, đồng hồ, TV, Chromebook, thiết bị nhà thông minh, điện thoại phổ thông không chạy Android và Google ngoài dòng Pixel. Máy chưa rõ loại hoặc tên thương mại phải vào hàng chờ duyệt. Không coi thị trường thiếu dữ liệu như một trường hợp loại trừ.

## Mốc đầu, các đời ở giữa và ngày cuối

| Nhánh | Mốc bắt đầu phải có | Ví dụ kiểm tra ở đầu kia của kỳ | Số năm cần rà |
|---|---|---|---:|
| Samsung | [Galaxy I7500, 2009](https://news.samsung.com/pl/30-lat-samsung-w-polsce-2009-rok-w-ktorym-zaczela-sie-era-galaxy-i-led) | [Galaxy A08 và A18 tại Việt Nam](https://news.samsung.com/vn/samsung-nang-tam-trai-nghiem-smartphone-hang-ngay-voi-galaxy-a18-va-galaxy-a08-moi), [W27 tại Trung Quốc](https://support-cn.samsung.com.cn/campaign/event/psg/2026/promotion/october/) | 18 |
| Google Pixel | [Pixel và Pixel XL, 2016](https://blog.google/products-and-platforms/devices/pixel/10-generations-pixel-history/) | [Pixel 10a, Pixel 11, 11 Pro, 11 Pro XL và 11 Pro Fold](https://support.google.com/pixelphone/answer/15738422?hl=en) | 11 |
| Xiaomi / Mi | [Mi 1, 2011](https://tech.sina.com.cn/i/2011-10-11/17216163629.shtml) | [Xiaomi 18 tại Trung Quốc](https://www.ithome.com/1/040/180.htm) | 16 |
| Redmi | [Redmi / Hongmi, 2013](https://s1.mi.com/open/130812/) | [REDMI K100 tại Trung Quốc](https://mobile.zol.com.cn/1265/12658540.html) | 14 |
| POCO | [POCO F1 / POCOPHONE F1, 2018](https://www.indiatoday.in/technology/news/story/xiaomi-poco-says-it-sold-poco-f1-phones-worth-over-rs-200-crore-in-5-minutes-in-first-sale-1326434-2018-08-29) | [POCO F9 Pro và F9 Ultra tại Singapore](https://www.mi.com/sg/support/terms/poco-f9-series-open-sale/) | 9 |

Các ví dụ năm 2026 dùng để kiểm tra chéo. Vẫn phải tìm mọi mẫu bán muộn hơn đến hết ngày chốt, kể cả dòng chưa có trong bảng. Chưa xác nhận mẫu mở bán cuối cùng trên toàn cầu của từng hãng.

**Quy ước ngày.** Dùng ngày bắt đầu bán lẻ hoặc giao máy thương mại có chứng cứ theo lịch địa phương của từng nơi bán. Dùng `cutoff_date = 2026-12-14`, tính cả ngày này. Tách ngày công bố, ngày đặt trước, ngày bán, ngày phát hành firmware và ngày lấy tài liệu. Máy chỉ công bố hoặc cho đặt trước vào ngày chốt nằm trong hàng chờ, không được ghi đã bán. Trường hợp đã xác nhận chỉ bán sau ngày chốt ghi `after_cutoff`. Chỉ cần một thị trường đủ điều kiện để đưa mẫu vào danh mục, từng biến thể phải có bằng chứng riêng. Với đời cũ chỉ có tháng hoặc năm, lưu khoảng ngày có thể xảy ra và độ chính xác. Nhận nếu cả khoảng kết thúc trước hoặc đúng hạn. Khoảng vắt qua hạn hoặc thiếu bằng chứng phải duyệt, không tự gán ngày 01/01. Build phát hành sau hạn không được tính vào độ phủ của kỳ này.

**Kiểm tra liên tục.** [Bảng 68 hàng](2026-12-14-phone-props-coverage.csv) bao phủ từng năm của năm nhánh. Mỗi hàng là một lượt đối soát, không phải một model. `pending` là chưa đối soát, ô số trống là chưa biết. Cột `us_pixel_reference_count` ghi số mẫu bắt đầu bán tại Google Store Mỹ theo năm, tổng 38. Đây là mốc đối chiếu riêng cho Mỹ. Một máy chỉ tính một lần trong thống kê toàn cầu theo năm bán đầu tiên, dù các thị trường có thể bán khác năm.

Đối chiếu mỗi năm theo **hãng → nhánh → dòng → thế hệ → mẫu → biến thể**. Từng dòng phải có danh sách tất cả thế hệ theo nguồn, bao gồm bản phụ, bản nhà mạng và bản đổi tên. Mỗi thế hệ chỉ được đóng khi toàn bộ mẫu và biến thể đạt yêu cầu. Số thế hệ bị nhảy hoặc năm không có mẫu mới cần ghi lý do có nguồn. Không suy ra model từ chuỗi số. Khi có nguồn xác nhận đời sớm hơn, mở rộng bảng về trước và chạy lại kiểm tra toàn kỳ.

**Chốt ngày cuối.** Bản Google Play đã tải dừng ở 13/12/2026. Đối chiếu phần còn thiếu đến hết 14/12 bằng thông tin mở bán của từng hãng, thị trường và nhà mạng, kể cả máy nội địa ngoài Google Play. Rà lại khi ngày 14 đã kết thúc ở các thị trường liên quan. Có thể dùng tài liệu đăng sau đó để xác minh một sự kiện xảy ra đúng hạn. Không cho phép tài liệu cập nhật muộn làm dịch ngày chốt. Chưa xác minh đủ ngày cuối thì giữ `cutoff_pending` và chỉ phát hành báo cáo tiến độ.

## Căn cứ khảo sát

Đếm trên bản làm việc có HEAD `dfb89e7`, gồm các thay đổi cục bộ chụp lại lúc 10:07 ngày 14/12/2026 (UTC+7). Mỗi hàng dưới đây dùng giá trị `brand` gốc. Cột tên máy đếm `market_name.casefold()` riêng trong từng nhãn. Các cột là phép đo khác nhau, không cộng hai kho.

| Bản chụp cục bộ | SHA-256 của byte gốc |
|---|---|
| `device-profiles.json` | `33f22057b83dd93a7c3018a8bdeb7627c00f56f5a78325efc446c519cdeca47f` |
| `audited-profiles.json` | `36502b372f36b8227f86495084bd72f5c607118c37713137011b10aae979b5f5` |

| Nhãn gốc | Bản ghi kho tổng | Mã model | Tên máy | Bản ghi kho kiểm định | Mã model trong kho kiểm định |
|---|---:|---:|---:|---:|---:|
| samsung | 564 | 169 | 46 | 0 | 0 |
| google | 93 | 29 | 29 | 6 (1 beta) | 6 |
| Xiaomi | 1.173 | 362 | 204 | 35 | 14 |
| POCO | 170 | 56 | 38 | 0 | 0 |
| Cộng theo nhãn | 2.000 | 616 | 317 | 41 | 20 |

- `shared/catalogs/device-profiles.json` có tổng cộng 4.112 hàng cho tất cả các hãng. `tools/profile-builder/audit_gate.py::audit_catalog` báo 4.067 hàng có lỗi theo quy tắc hiện tại. Một lỗi có thể chỉ là thiếu bằng chứng nguồn. Bảo toàn kho cũ khi nhập dữ liệu.
- `shared/catalogs/audited-profiles.json` có 41 hàng qua kiểm tra Python, gồm 35 Xiaomi từ 10 tên máy, 5 Pixel có nhãn `official_ota` và một Google Pixel 7 beta. Con số 7 trong `STATE.md` là mốc cũ. Cần đối chiếu nguồn từng trường trước khi tính theo tiêu chí mới.
- Có 735 hàng Xiaomi mang tên Redmi, 6 hàng mang tên POCO và 16 hàng bắt đầu bằng K30. Có 40 nhóm `(brand, model, release)` trong bốn nhãn của kho tổng chứa nhiều build khác nhau. Không dùng riêng tên, mã model hoặc phiên bản Android làm khóa.
- `shared/catalogs/build_catalogs.py` có giá trị mặc định cho SDK, kernel và phần cứng, đồng thời ghi lại cả kho nhà mạng. Đầu vào gốc chỉ có 4.091 hàng thiết bị. Build mới phải xuất ra thư mục riêng.
- `CatalogRepository` trên desktop đọc kho tổng, `DarkLor.ProfileServer/Program.cs` mặc định đọc kho kiểm định. `ProfileStoreService.ReloadCatalogFromDisk` có thể bỏ qua hàng không hợp lệ hoặc trùng. `DarkLor.UI.csproj` sao chép toàn bộ `shared/catalogs/**` khi publish. Tách báo cáo, nguồn thô và dữ liệu thử khỏi thư mục đó.

**Mốc đối chiếu công khai.** [Danh sách Google Play](https://storage.googleapis.com/play_public/supported_devices.html) cập nhật ngày 13/12/2026. Bản [CSV](https://storage.googleapis.com/play_public/supported_devices.csv) đã đọc có 55.097 hàng dữ liệu, UTF-16LE có BOM, SHA-256 `0b763aa2f59530f84705018e1b65fc2f3c6b43190a27a4233e0162a3c245fff0`. Lọc sáu nhãn thô được 4.407 hàng ứng viên gồm Samsung 3.437, Google 131, Xiaomi 366, Mi 1, Redmi 371 và POCO 101. Có 47 hàng Samsung trống tên. Bốn cột CSV không cho biết chắc loại thiết bị, thị trường hay firmware. [Google mô tả giới hạn danh sách](https://support.google.com/googleplay/answer/1727131?hl=en). Phải bổ sung nguồn hãng cho máy nội địa, máy cũ và máy mới chưa xuất hiện.

Thử đối chiếu Pixel theo tên chính xác, chọn nhãn Google có tên bắt đầu bằng Pixel, bỏ Pixel C, Pixel Slate, Pixel Tablet, Pixelbook và mọi tên chứa Watch, không phân biệt hoa thường khi lọc. Còn 38 tên, trong đó 29 tên khớp kho tổng. **9 tên cần rà soát** gồm Pixel, Pixel XL, Pixel 2, Pixel 2 XL, Pixel 3, Pixel 3 XL, Pixel 4a, Pixel 4a (5G) và Pixel 5a 5G. Đây là chênh lệch tên tại ngày khảo sát, chưa chứng minh thiếu chính xác 9 biến thể.

Bản chụp đầu phiên có 4.120 hàng tổng và 36 hàng kiểm định. Trong lúc khảo sát, kho làm việc được cập nhật, thêm hai tên Pixel 10a và Pixel 11 Pro Fold vào tập đối chiếu. Vì vậy phải xác minh hash của cả hai tệp trước mỗi lần so sánh, kể cả khi HEAD không đổi.

## Ma trận kiểm kê

Các nhóm dưới đây giúp chia việc. Mọi hàng không khớp quy tắc đều phải được xét tiếp, kể cả dòng mới hoặc chỉ bán ở một quốc gia. Lưu đường dẫn chi tiết đến nguồn xác nhận từng mẫu, ngày truy xuất và bản băm của nguồn.

| Nhóm báo cáo | Các họ máy cần rà soát trước | Nguồn đối chiếu và trường hợp dễ nhầm |
|---|---|---|
| Samsung | Galaxy S, Note, Z Fold/Flip, Fold đời đầu, A, M, F, J, C, E, On, Grand, Core, Ace, Mini, Young, XCover, W, dòng Android đời cũ và bản nhà mạng | [Samsung Việt Nam](https://www.samsung.com/vn/smartphones/) và trang hỗ trợ Samsung theo nước. Phân biệt 4G/5G, FE, Plus, Ultra, mã phần cứng và thị trường. Không chỉ lọc tiền tố SM. |
| Google Pixel | Đời đầu đến đời cuối trong kỳ, XL, a, Pro, Pro XL, Fold và Pro Fold | [Thông số điện thoại Pixel](https://support.google.com/pixelphone/answer/7158570?hl=en). Giữ riêng Pixel 4a và 4a (5G), tách beta khỏi stable. |
| Xiaomi / Mi | Dòng số, T, Lite, SE, X, Pro, Ultra, Max, Note, MIX, MIX Fold/Flip, Civi, CC, Mi A và các dòng nội địa | [Xiaomi](https://www.mi.com/global/phone/) và [danh sách hỗ trợ, kết thúc hỗ trợ](https://trust.mi.com/misrc/updates/phone). Tra cứu thêm trang từng nước và Trung Quốc. |
| Redmi thuộc Xiaomi | Dòng số, A, C, Note, K, Turbo, S, Y, Go, Prime và các bản theo thị trường | Dùng [trang sản phẩm Xiaomi](https://www.mi.com/global/mobile/) cùng tài liệu hỗ trợ từng mã. Máy đổi tên phải có quan hệ nguồn rõ ràng. |
| POCO | POCOPHONE F1, F, X, M, C và các bản GT, Pro, Ultra, phiên bản khu vực | [POCO](https://www.mi.com/global/poco/). Trong CSV, POCO F1 và M5s nằm dưới Xiaomi, POCO F5 nằm dưới Redmi. Loại POCO Pad. |

### Quy tắc chốt phạm vi toàn cầu

1. **Lập sổ thị trường theo từng hãng.** Tạo danh sách từ hợp của bộ chọn quốc gia trên các trang hãng, thị trường ghi trong tài liệu phát hành và các biến thể đã biết trong kho cũ. Kiểm tra tối thiểu các nhóm Bắc Mỹ, Mỹ Latinh, châu Âu, Trung Đông, châu Phi, Ấn Độ và Nam Á, Trung Quốc đại lục, Hong Kong/Đài Loan, Nhật Bản, Hàn Quốc, Đông Nam Á và châu Đại Dương. Mỗi nước có mặt trong nguồn là một hàng riêng. Mỗi nhóm còn trống cũng cần một hàng để duyệt. Đây là danh sách kiểm tra ban đầu, không phải giới hạn thị trường.
2. **Đối chiếu theo kỳ.** Với mỗi hãng và thị trường, ghi kỳ chốt, URL và SHA-256 của tài liệu sản phẩm hiện hành, hỗ trợ hoặc lưu trữ, cùng tài liệu nhà mạng nếu phát hiện mẫu độc quyền. Chỉ đóng hàng ở trạng thái `reviewed` khi đã đối soát các nguồn liên quan, hoặc `no_sales` nếu có bằng chứng hãng không bán tại đó. Trang biến mất thì tìm tài liệu hãng đã lưu hoặc tài liệu nhà mạng. `unavailable` và `pending` đều chặn tuyên bố đủ toàn cầu. Không suy ra "không bán" từ việc tìm không thấy.
3. **Phân biệt nơi bán và biến thể.** Nhiều nước dùng chung mã phần cứng, cấu hình và cùng nhánh phát hành chính thức thì ghi một `variant_id` với danh sách `markets[]`. Chỉ tách khi khác mã máy, bản phần cứng, nhánh firmware khu vực hoặc nhánh riêng nhà mạng có chứng cứ. Chưa đủ chứng cứ dùng chung thì giữ liên kết ở `review`. Một nguồn build chỉ được gán cho nhiều biến thể nếu tài liệu liệt kê rõ các mã và phạm vi tương ứng. Lưu liên kết độc lập cho từng biến thể.
4. **Xác minh stable.** Phải có thông báo phát hành, danh mục firmware hoặc tài liệu cập nhật từ hãng hay nhà mạng xác nhận bản thương mại, mã máy, nhánh và phiên bản. Cho phép bản lưu có thể truy nguyên của các nguồn đó. Bản ghi kiểm thử đã làm sạch có thể chứng minh từng giá trị props, tự nó chưa xác nhận kênh phát hành. Thiếu chứng cứ kênh hoặc phạm vi thì giữ `partial` với lý do `release_unverified`. Không tự chuyển beta thành stable theo tuổi bản ghi.

## Phương án

1. **Mở rộng trực tiếp kho cũ.** Ít thay đổi phần mềm, nhưng mất dấu trường suy đoán và không thấy mẫu vắng mặt. Việc tạo lại từ đầu vào cũ còn có thể bỏ sót dữ liệu bổ sung.
2. **Chỉ nhận máy đã có đầy đủ props.** Dễ kiểm tra mỗi hàng. Các dòng thiếu nguồn sẽ biến mất khỏi báo cáo và không thể đo khoảng trống.
3. **Đề xuất chọn danh mục máy và bộ props có nguồn tách riêng.** Mọi mẫu có thể xuất hiện trong danh mục trước khi có build. Báo cáo nối hai tập qua mã biến thể ổn định. Chi phí ban đầu là duyệt bí danh, khu vực và hồ sơ nguồn. Về sau bổ sung mỗi hãng bằng dữ liệu, dùng chung bộ kiểm tra.

## Quy tắc dữ liệu

- **Dòng → thế hệ → mẫu → biến thể → build.** `family_id` là dòng, `generation_id` là thế hệ có chứng cứ trong dòng, `phone_id` là mẫu bán ra, `variant_id` là mã ổn định được cấp trong bảng đối chiếu cho một mẫu, mã phần cứng, khu vực, nhà mạng và phân bản phần cứng nếu có. `build_key` là bộ `(variant_id, channel, build_id, incremental)`. Mã không phụ thuộc thứ tự hàng hoặc tên hiển thị. Sửa tên không đổi mã. Không tự ghép hai mẫu chỉ vì có chung tên mã nội bộ. Ghi quan hệ đổi tên vào `related_phone_ids`.
- **Nguồn.** Giữ nguyên bốn cột Google, bổ sung hàng từ tài liệu hãng và hai kho cũ. Định danh hàng nguồn bằng SHA-256 của mảng JSON UTF-8 gồm nguồn logic và các giá trị gốc, sắp khóa, không khoảng trắng. Gộp hàng giống hệt kèm số lần xuất hiện. Quyết định `include`, `exclude` hoặc `review` phải có lý do và nguồn. Một hàng có thể chỉ ra nhiều biến thể nếu có chứng cứ tách vùng. Máy đã biết tên nhưng chưa rõ biến thể vẫn tính vào mẫu thiếu dữ liệu.
- **Hồ sơ props.** Dùng dữ liệu công khai của hãng hoặc bản ghi kiểm thử đã loại thông tin cá nhân. Lưu `brand, manufacturer, model, market_name, device, product, release, sdk, build_id, incremental`. Bắt buộc có nguồn cho từng giá trị. `security_patch, first_api_level, soc_model, cpu_abis, ram_mb, gpu_renderer` là trường bổ sung, cho phép null khi chưa rõ. Giữ riêng `brand` gốc và nhóm báo cáo. Chỉ dùng trường cho phép, không thu thập IMEI, serial, tài khoản, khóa, token hoặc dữ liệu cá nhân. Từ chối nguồn chưa làm sạch.
- **Kiểm tra.** SDK nguyên dương và phù hợp phiên bản theo [bảng Android API](https://developer.android.com/tools/releases/platforms), ngày đúng lịch nếu có, cấp API đầu tiên không vượt SDK hiện tại. Không tự điền phần cứng, ngày hoặc thị trường. `global` phải có nguồn, `unknown` chờ duyệt. Chỉ dùng `not_applicable` khi có bằng chứng trường đó không áp dụng. Bản ghi trùng tuyệt đối gộp nguồn, giá trị khác nhau trên cùng khóa chuyển cả nhóm sang `conflict`. Các nguồn khác build, khác vùng không được bổ khuyết cho nhau.
- **Trạng thái.** Mỗi biến thể có một trạng thái theo thứ tự ưu tiên `verified` khi có ít nhất một stable hợp lệ, `conflict` khi còn xung đột và chưa có stable hợp lệ, `beta_only` khi chỉ có beta hợp lệ, `partial` khi có dữ liệu thiếu, `missing` khi chưa có dữ liệu. Mọi xung đột đều vào báo cáo kể cả khi tồn tại build khác hợp lệ. Hàng `review` nằm ở tầng kiểm kê và không tự động được xuất.
- **Đóng gói.** Tạo gói JSON độc lập phục vụ kiểm thử tương thích, kèm bảng CSV các mục thiếu, quyết định nguồn và manifest SHA-256. Đọc thử bằng .NET trong thư mục tạm. Không ghi đè hai kho hiện hành, không thay đổi ROM, luồng đổi thông tin máy, chứng thực hay đồng bộ máy thật. Mọi thay đổi tích hợp sau đó phải duy trì lựa chọn chính xác theo biến thể và quyền truy cập kho cũ.

## Cách nghiệm thu

| Chỉ số | Tử số và mẫu số | Điều kiện hoàn tất |
|---|---|---|
| Đối soát nguồn | Hàng đã có quyết định cuối / tổng hàng ứng viên của tất cả nguồn đã chốt, có tính số lần lặp | 100%, không còn `review` hoặc dòng chưa phân loại. Loại trừ phải có lý do. |
| Độ phủ thời gian | Hàng năm đã đối soát / toàn bộ hàng năm bắt buộc | 68/68 theo mốc hiện có, không khuyết năm, không còn `cutoff_pending`. Năm không phát hành phải có chứng cứ. |
| Độ phủ dòng và thế hệ | Dòng đã đủ tất cả thế hệ / tổng dòng. Báo thêm số thế hệ đủ mọi mẫu / tổng thế hệ của từng dòng. | 100% cho từng hãng, nhánh và dòng. Một mẫu đại diện không đủ điều kiện. |
| Độ phủ mẫu | Mẫu đã đủ tất cả biến thể `verified` / mọi mẫu trong phạm vi, kể cả chưa phân giải biến thể | 100% cho từng hãng và từng dòng. Mẫu chưa rõ biến thể không vào tử số. |
| Độ phủ biến thể | Biến thể `verified` / mọi biến thể đã xác định | 100% trong từng mẫu. Báo riêng mẫu thiếu bản đồ biến thể, phải bằng 0. |
| Chất lượng gói | Khóa, nguồn, trường bắt buộc, số lượng và hash sau khi đọc lại | Không trùng khóa, không xung đột còn mở, không mất hàng, không lộ định danh, cùng đầu vào cho cùng byte. |

Mẫu số trống hiển thị `N/A` và chặn công bố hoàn tất cho nhóm bắt buộc. Chỉ tuyên bố “đủ theo bộ nguồn đến hết 14/12/2026” khi đủ cả bốn nhóm, có xác nhận rà soát nguồn hãng từng khu vực, không có mục chờ và đạt mọi điều kiện trên. Nếu thiếu dữ liệu, vẫn phát hành báo cáo tiến độ có danh sách thiếu. Lưu bản trước để phục hồi khi phát hiện hồi quy. Mỗi kỳ cập nhật so sánh số tăng, giảm, ngoại lệ mới và mẫu biến mất với kỳ trước.
