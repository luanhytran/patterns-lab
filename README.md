# Patterns Lab

Mỗi thư mục trong `src/` là một demo nhỏ chạy được cho một cặp **"vấn đề A → giải pháp B"** trong cheatsheet.
Mục tiêu không phải là code đẹp, mà là **tự tay làm hỏng hệ thống rồi thấy pattern cứu nó thế nào**.

## Yêu cầu

- .NET SDK 10 (nếu đang dùng bản khác, đổi `<TargetFramework>` trong file `.csproj` và đổi số phiên bản package cho khớp, ví dụ `9.*`)
- Docker (cho Redis, và sau này Postgres/RabbitMQ)

## Demo hiện có

| # | Thư mục | Vấn đề (A) | Giải pháp (B) |
| --- | --- | --- | --- |
| 01 | `src/01-CacheAside` | DB bị đọc đi đọc lại, nhiều request cùng lúc dội vào khi cache trống | Cache-aside (Redis) + chống cache stampede |
| 02 | `src/02-Resilience` | Service ngoài lỗi/chậm làm request treo, lỗi lan rộng | Timeout + Retry (backoff, jitter) + Circuit breaker (Polly) |

## Chạy

```bash
docker compose up -d                      # dựng Redis
dotnet run --project src/01-CacheAside    # http://localhost:5101
dotnet run --project src/02-Resilience    # http://localhost:5102
```

Mỗi demo có `README.md` riêng với các thí nghiệm cụ thể.

## Cách học (quan trọng hơn code)

1. Chạy bản **chưa có pattern** trước, nhìn thấy nó hỏng.
2. Bật pattern, chạy lại đúng thí nghiệm đó, so sánh số liệu.
3. **Phá thử**: tắt Redis (`docker compose stop redis`), làm service chậm, sửa tham số. Ghi lại điều gì xảy ra.
4. Đọc lại cột "Cái giá" trong cheatsheet và tìm xem cái giá đó xuất hiện ở đâu trong demo.

## Demo nên làm tiếp (theo thứ tự đề xuất)

3. Idempotency key cho API thanh toán (Postgres)
4. Outbox pattern + RabbitMQ (MassTransit hoặc RabbitMQ.Client)
5. Background job với Hangfire / `BackgroundService`
6. Optimistic concurrency với EF Core (`rowversion` / `xmin`)

Docker compose đã có sẵn Postgres và RabbitMQ (profile `later`) cho các demo này.
