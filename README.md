# Đề tài 07 – Support Ticket System

## Chạy nhanh
Yêu cầu: Docker Desktop đang chạy. Giải nén ZIP, mở PowerShell tại thư mục `SupportTicketSystem`, chạy:

```powershell
docker compose up --build -d
```

Mở giao diện: http://localhost:8080  
Swagger: http://localhost:8080/swagger  
RabbitMQ: http://localhost:15672 (supportmq / supportmq123)

Dừng: `docker compose down`  
Xóa cả dữ liệu DB: `docker compose down -v`

## Thành phần
- ASP.NET Core 8 Minimal API + Swagger
- PostgreSQL 16
- RabbitMQ 3 Management
- Assignment Worker: tự phân nhóm và gán nhân viên theo mức ưu tiên
- SignalR: đẩy cập nhật tới nhóm người gửi
- Giao diện web tạo và theo dõi ticket

## API
- `POST /tickets`
- `GET /tickets`
- `GET /tickets/{id}`
- `PATCH /tickets/{id}/status`
- `GET /users/{userId}/tickets`
- `GET /health`
- SignalR: `/hubs/notifications`

POST body:
```json
{
  "requesterName":"Nguyen Van A",
  "requesterEmail":"a@example.com",
  "subject":"Không đăng nhập được",
  "description":"Tôi không thể đăng nhập.",
  "priority":"High"
}
```

Trạng thái: `New`, `Assigned`, `InProgress`, `Resolved`.  
Ưu tiên: `Low`, `Normal`, `High`, `Urgent`.

## Kiểm tra build
Trong PowerShell, chạy:

```powershell
.\scripts\verify.ps1
```

Lệnh này build cả API và Worker ở cấu hình Release, sau đó kiểm tra cấu hình Docker Compose. Để chạy đầy đủ luồng cần Docker Desktop đang hoạt động.

## 7 phần commit
Lịch sử Git được chia thành các phần chức năng: hạ tầng, API và lưu trữ, assignment worker, giao diện, hướng dẫn chạy, script commit an toàn, và kiểm tra build.
