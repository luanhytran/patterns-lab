# Demo 02: Timeout + Retry + Circuit breaker (Polly)

**Vấn đề (A):** service ngoài thỉnh thoảng lỗi, đôi khi chậm, đôi khi chết hẳn. Nếu gọi thẳng thì request của bạn treo hoặc lỗi theo, và còn dồn thêm tải vào service đang yếu.
**Giải pháp (B):** pipeline `timeout → retry (backoff + jitter) → circuit breaker → timeout mỗi lần gọi`.
**Cái giá:** retry có thể làm tăng tải khi hệ thống đang yếu; phải chọn ngưỡng hợp lý; mạch mở có thể từ chối cả request lẽ ra thành công.

## Chạy

```bash
dotnet run --project src/02-Resilience
```

Không cần Docker. Quan sát cửa sổ console: các dòng `RETRY`, `CIRCUIT MỞ`, `NỬA MỞ`, `ĐÓNG` là nơi bạn "thấy" pattern làm việc.

## Thí nghiệm

Service ngoài có 4 chế độ: `ok`, `flaky` (60% lỗi 503), `slow` (chờ 3 giây), `down` (luôn 503).

### 1. Bình thường

```bash
curl -X POST http://localhost:5102/downstream/mode/ok
curl http://localhost:5102/client/data
```

Trả về 200, nhanh.

### 2. Retry cứu lỗi thoáng qua (`flaky`)

```bash
curl -X POST http://localhost:5102/downstream/mode/flaky
for i in $(seq 1 10); do curl -s -o /dev/null -w "%{http_code} %{time_total}s\n" http://localhost:5102/client/data; done
curl http://localhost:5102/stats
```

Xem console: nhiều dòng `RETRY`. Phần lớn request vẫn ra 200 dù service ngoài lỗi 60%. So `clientRequests` với `downstreamCalls`: service ngoài nhận **nhiều lần gọi hơn** số request của client. Đó là cái giá của retry.

(PowerShell: `1..10 | % { try { (Invoke-WebRequest http://localhost:5102/client/data -SkipHttpErrorCheck).StatusCode } catch { $_.Exception.Message } }`)

### 3. Timeout chặn request chậm (`slow`)

```bash
curl -X POST http://localhost:5102/downstream/mode/slow
curl -w " (%{time_total}s)\n" http://localhost:5102/client/data
```

Không phải chờ 3 giây của service ngoài. Mỗi lần gọi bị cắt ở 1 giây, và tổng không vượt 6 giây.

### 4. Circuit breaker khi service chết hẳn (`down`)

```bash
curl -X POST http://localhost:5102/downstream/mode/down
for i in $(seq 1 12); do curl -s -w " -> %{http_code} (%{time_total}s)\n" http://localhost:5102/client/data; done
curl http://localhost:5102/stats
```

Lúc đầu mỗi request tốn thời gian vì retry. Sau vài lần thất bại, console in `CIRCUIT MỞ`, các request sau trả về 503 gần như tức thì với thông báo "circuit đang mở". `downstreamCalls` ngừng tăng: bạn đã **thôi dội tải vào service đang hỏng**.

### 5. Tự phục hồi

Sau khi mạch mở, đợi 10 giây rồi:

```bash
curl -X POST http://localhost:5102/downstream/mode/ok
curl http://localhost:5102/client/data
```

Console in `NỬA MỞ`, request dò thành công rồi `ĐÓNG`. Lưu ý `POST .../mode/...` đặt lại bộ đếm nhưng không đặt lại trạng thái circuit.

## Phá thử

- Tắt `UseJitter`, chạy thí nghiệm 2 từ nhiều terminal cùng lúc. Các lần retry đồng loạt có thể tạo đợt sóng tải. Bật lại để so sánh.
- Đổi `MaxRetryAttempts` thành 10 ở chế độ `down` để thấy retry quá tay khuếch đại tải ra sao.
- Thêm **fallback**: khi mạch mở, trả dữ liệu cache hoặc giá trị mặc định thay vì 503 (xem `AddFallback`). Đây là bước nối giữa demo này và demo 01.
- Thử thêm `Idempotency-Key` cho một endpoint POST rồi bật retry: retry chỉ an toàn khi thao tác idempotent. Đây là lý do pattern "idempotency key" luôn đi cùng retry.

## Ghi chú

- `AddResilienceHandler` nằm trong `Microsoft.Extensions.Http.Resilience`, xây trên Polly v8. Muốn cấu hình nhanh theo mặc định có thể dùng `AddStandardResilienceHandler()`, nhưng viết tay từng lớp thế này giúp hiểu thứ tự và vai trò.
- Thứ tự quan trọng: retry nằm ngoài circuit breaker nên mỗi lần thử lại đều được breaker đếm; timeout từng lần nằm trong cùng để một lần gọi chậm bị tính là thất bại.
