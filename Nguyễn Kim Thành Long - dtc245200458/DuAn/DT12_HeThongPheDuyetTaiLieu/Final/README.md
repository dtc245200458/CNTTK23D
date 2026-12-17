# Đề tài 12 – Hệ thống Phê duyệt Tài liệu Phân tán (Document Approval Distributed System)

Giải pháp hoàn chỉnh bằng **.NET 10**, **SQLite (WAL + ValueConverter UTC ISO-8601)**, **Transactional Outbox Pattern**, **RabbitMQ (Topic Exchange + DLX/DLQ)**, **Notification Microservice (Database-per-Service)**, **SignalR Realtime Push**, và **Web Dashboard SPA**.

---

## 1. Kiến trúc tổng thể

```text
Client (Web Dashboard SPA / Console E2E)
   │
   ▼ HTTP/JSON + SignalR (/hubs/notifications)
Document.Api (Port 5001)
   ├── SQLite: document_approval.db (Documents, DocumentHistories, DocumentComments, DocumentAttachments, OutboxMessages)
   ├── OutboxPublisherWorker (BackgroundService, poll 1.5s, exponential backoff)
   └── SignalR NotificationHub (/hubs/notifications)
          │
          ▼ AMQP 0-9-1 (Exchange: document.events, topic, durable)
       RabbitMQ (Port 5672 / UI 15672)
          ├── Queue: document.notifications.queue (binding: document.*)
          └── DLX (document.dlx) -> DLQ: document.notifications.dlq
          │
          ▼ AsyncEventingBasicConsumer (Prefetch 10, Manual ACK, Retry x-retry-count <= 3)
Notification.Service (Port 5002)
   ├── SQLite: notifications.db (Database-per-Service, Unique Index EventId+Recipient)
   └── SignalRForwarder -> POST http://localhost:5001/internal/notifications/broadcast
```

---

## 2. State Machine & Quy tắc nghiệp vụ

- **5 trạng thái:** `Draft` → `Submitted` → `Approved` / `Rejected` / `Cancelled`; và `Rejected` → `Draft` (`revise`).
- **Optimistic Concurrency Control:** Dùng `Version` (`[ConcurrencyCheck]`) + `expectedVersion` / header `If-Match`. Xung đột đồng thời trả `409 Conflict`.
- **Idempotency:** `POST /documents` hỗ trợ header `Idempotency-Key` chống tạo bản ghi trùng lặp.
- **Separation of Duties:** Bật `Workflow:PreventSelfApproval = true` trong `appsettings.json` — người tạo (`Creator`) không được tự phê duyệt/từ chối tài liệu của chính mình (`403 Forbidden`).
- **Audit Trail:** Mọi hành động ghi 1 dòng bất biến vào `DocumentHistories`.

---

## 3. Topology RabbitMQ

| Thành phần | Tên | Loại / Cấu hình |
|---|---|---|
| Exchange chính | `document.events` | `topic`, `durable: true` |
| Dead Letter Exchange | `document.dlx` | `direct`, `durable: true` |
| Queue chính | `document.notifications.queue` | `durable: true`, bind `document.*`, DLX = `document.dlx` |
| Dead Letter Queue | `document.notifications.dlq` | `durable: true`, bind `document.notifications.dead` |

Routing Keys: `document.created`, `document.submitted`, `document.approved`, `document.rejected`, `document.revised`, `document.cancelled`, `document.commented`.

---

## 4. Danh sách API chính

### `Document.Api` (`http://localhost:5001`)
- `POST /documents` (tạo `Draft`, hỗ trợ `Idempotency-Key`)
- `GET /documents` (lọc `status`, `creator`, `approver`, `priority`, `category`, `search`, `overdueOnly`, phân trang)
- `GET /documents/{id}` (chi tiết kèm `history`, `comments`, `attachments`)
- `PUT /documents/{id}`, `DELETE /documents/{id}` (chỉ khi `Draft`)
- `POST /documents/{id}/submit`, `approve`, `reject` (bắt buộc `reason`/`note`), `revise`, `cancel`
- `POST /documents/{id}/attachments`, `GET .../download`, `DELETE ...`
- `GET /documents/{id}/comments`, `POST /documents/{id}/comments`
- `GET /documents/stats`, `GET /documents/export/csv`
- `GET /outbox`, `POST /outbox/{id}/retry`
- `GET /api/notifications`, `unread-count`, `POST .../read`, `mark-all-read`
- `GET /health`, `GET /scalar/v1` (API Docs)

### `Notification.Service` (`http://localhost:5002`)
- `GET /notifications`, `GET /notifications/unread-count`, `POST /notifications/{id}/read`, `POST /notifications/mark-all-read`, `GET /health`

---

## 5. Hướng dẫn chạy nhanh

### Cách 1: Chạy 1-click (Khuyên dùng)
```powershell
cd Final
.\start-all.ps1
```
*(Nếu Docker Desktop đang chạy, script tự động bật RabbitMQ; nếu chưa có Docker, hệ thống vẫn chạy ổn định và lưu event vào `OutboxMessages` trạng thái `Pending`.)*

### Cách 2: Chạy thủ công từng terminal
```powershell
# Terminal 1 (tùy chọn): RabbitMQ
cd Final
docker compose up -d

# Terminal 2: Notification.Service (5002)
cd Final\Notification.Service
dotnet run --launch-profile http

# Terminal 3: Document.Api (5001)
cd Final\Document.Api
dotnet run --launch-profile http

# Terminal 4: Chạy kiểm thử tự động E2E 10 bước
cd Final\Document.Client
dotnet run
```

---

## 6. Kịch bản Demo chấm điểm nhanh
1. Mở Web Dashboard tại `http://localhost:5001` — kiểm tra 8 thẻ KPI và các pill trạng thái hệ thống.
2. Dùng **Bộ chuyển đổi người dùng** sang `nguyen.kim.thanh.long`, tạo tài liệu mới và bấm **Gửi duyệt (Submit)**.
3. Thử bấm **Phê duyệt** khi vẫn đang là `nguyen.kim.thanh.long` → hệ thống chặn `403 Forbidden` (Separation of Duties).
4. Chuyển sang `truong.phong.hc` → thấy chuông thông báo tăng số chưa đọc + Toast SignalR → lọc **Chờ tôi duyệt** → bấm **Phê duyệt**.
5. Bấm nút **⚡ Test Xung Đột (409)** trên thanh công cụ để chứng minh Optimistic Concurrency (`200 OK` vs `409 Conflict`).
6. Mở tab **📡 Giám sát & Outbox** để xem sơ đồ luồng phân tán và lịch sử OutboxMessages.
