# Demo 01: Cache-aside + chống cache stampede

**Vấn đề (A):** đọc sản phẩm từ DB chậm (giả lập 500ms), và khi cache trống thì nhiều request cùng lúc đều xuống DB.
**Giải pháp (B):** cache-aside bằng Redis, thêm khóa theo key và TTL jitter để chống stampede.
**Cái giá:** dữ liệu có thể cũ tới hết TTL; phải tự lo invalidate; thêm logic khóa.

## Chạy

```bash
docker compose up -d          # ở thư mục gốc repo
dotnet run --project src/01-CacheAside
```

## Thí nghiệm

Mỗi thí nghiệm bắt đầu bằng `POST /reset` để cache trống và đếm lại từ 0.

### 1. Không cache

```bash
curl -X POST http://localhost:5101/reset
curl -w " (%{time_total}s)\n" http://localhost:5101/product/1/no-cache
curl -w " (%{time_total}s)\n" http://localhost:5101/product/1/no-cache
```

Cả hai lần đều ~0.5s. Mỗi lần đều đọc DB.

### 2. Cache-aside: nhanh ở lần 2, nhưng gặp stampede ở lần đầu

```bash
curl -X POST http://localhost:5101/reset
curl -w " (%{time_total}s)\n" http://localhost:5101/product/1/cache-aside   # ~0.5s (miss)
curl -w " (%{time_total}s)\n" http://localhost:5101/product/1/cache-aside   # nhanh (hit)
```

Giờ gây stampede: 50 request đồng thời lên key đang trống.

Bash:

```bash
curl -X POST http://localhost:5101/reset
seq 1 50 | xargs -P 50 -I{} curl -s -o /dev/null http://localhost:5101/product/1/cache-aside
curl http://localhost:5101/stats
```

PowerShell 7+:

```powershell
Invoke-RestMethod -Method Post http://localhost:5101/reset
1..50 | ForEach-Object -Parallel { Invoke-RestMethod http://localhost:5101/product/1/cache-aside | Out-Null } -ThrottleLimit 50
Invoke-RestMethod http://localhost:5101/stats
```

**Kỳ vọng:** `dbHits` lớn, gần 50 (mọi request đều miss rồi cùng xuống DB). Đây là stampede.

### 3. Bản có chống stampede

Lặp lại đúng lệnh trên nhưng đổi `cache-aside` thành `safe`.

**Kỳ vọng:** `dbHits` = 1. Các request còn lại chờ khóa rồi đọc từ cache.

## Phá thử

- Tắt Redis: `docker compose stop redis`, gọi lại endpoint. Chuyện gì xảy ra? Cache chết có nên làm API chết theo không? Thử bọc các lời gọi Redis bằng try/catch để rơi về đọc DB (graceful degradation).
- Đổi `BaseTtl` thành 5 giây, gọi liên tục, quan sát `dbHits` tăng theo từng chu kỳ hết hạn.
- Sửa dữ liệu "trong DB" (đổi giá trong `FakeDatabase`), thấy cache trả giá cũ tới hết TTL. Thêm endpoint `PUT` xóa key sau khi cập nhật (invalidate).

## Giới hạn của bản demo (nên biết)

- `SemaphoreSlim` chỉ khóa trong **một process**. Nếu chạy nhiều instance, mỗi instance vẫn có thể rebuild một lần. Muốn một lần duy nhất trên toàn cụm, dùng khóa phân tán qua Redis (`LockTakeAsync` / `LockReleaseAsync`, hoặc thư viện như RedLock.net) và chấp nhận thêm độ phức tạp.
- Trong sản phẩm thực tế có thể dùng `HybridCache` của .NET (đã có stampede protection sẵn). Tự viết ở đây để thấy rõ cơ chế.
- Dictionary `_locks` chỉ lớn lên, không dọn. Với số key lớn cần cách khác (ví dụ khóa theo băm của key).
