# Hệ thống Đấu giá Trực tuyến Phân tán (Distributed Auction System)

Hệ thống đấu giá trực tuyến xây dựng theo kiến trúc **Microservices** trên nền tảng **.NET 10**, kết hợp giao tiếp đồng bộ (**REST API**, **gRPC**), giao tiếp bất đồng bộ qua hàng đợi thông điệp (**RabbitMQ**) và cập nhật thời gian thực (**SignalR**).

## 1. Kiến trúc & Các thành phần hệ thống

| Thành phần | Cổng (Port) | Vai trò |
| :--- | :---: | :--- |
| **`Auction.Api`** | `5064` | REST API quản lý phiên đấu giá, tiếp nhận lượt trả giá, phát sự kiện lên RabbitMQ và chạy `AuctionClosingService` tự động đóng phiên hết hạn mỗi 10 giây. |
| **`BidValidator.Grpc`** | `5088` | gRPC Service kiểm tra tính hợp lệ của lượt trả giá (trạng thái phiên, thời gian hiệu lực, giá đặt mới so với giá hiện tại và bước giá tối thiểu). |
| **`Auction.Hub`** | `5129` | SignalR Hub lắng nghe sự kiện từ RabbitMQ và đẩy thông báo cập nhật giá, đóng phiên theo thời gian thực tới các trình duyệt đang kết nối. |
| **`Audit.Worker`** | — | Background Worker tiêu thụ sự kiện từ hàng đợi `audit.worker.queue` (RabbitMQ) và lưu lịch sử trả giá vào bảng `"BidRecords"` trong PostgreSQL. |
| **`Shared`** | — | Thư viện dùng chung các mô hình dữ liệu (`AuctionItem`, `BidRecord`) và sự kiện tích hợp (`BidPlacedEvent`). |
| **`demo.html`** | — | Giao diện web minh họa tạo phiên, đặt giá real-time trên nhiều tab trình duyệt, xem lịch sử trả giá và đóng phiên thủ công. |
| **PostgreSQL** (`auction-postgres`) | `5432` | Cơ sở dữ liệu lưu trữ thông tin phiên đấu giá (`"Auctions"`) và lịch sử trả giá (`"BidRecords"`). |
| **RabbitMQ** (`auction-rabbitmq`) | `5672` | Message Broker điều phối sự kiện đặt giá qua fanout exchange `auction.events`. |

## 2. Yêu cầu môi trường

* [.NET 10 SDK](https://dotnet.microsoft.com/)
* [Docker Desktop](https://www.docker.com/products/docker-desktop/)

## 3. Hướng dẫn khởi chạy

### Bước 1: Khởi động hạ tầng Docker (PostgreSQL & RabbitMQ)

    docker compose up -d

### Bước 2: Chạy đồng thời 4 Microservices

    "BidValidator.Grpc","Auction.Api","Auction.Hub","Audit.Worker" | ForEach-Object {
        Start-Process powershell -WorkingDirectory $PWD -ArgumentList "-NoExit","-Command","dotnet run --project src/$_"
    }

### Bước 3: Mở giao diện Web Demo Real-time
Mở file `demo.html` trên **2 tab trình duyệt** đặt cạnh nhau (hoặc chạy qua `python -m http.server 5500` và truy cập `http://localhost:5500/demo.html`) để kiểm thử luồng tạo phiên, đặt giá nhảy số tức thì giữa các tab, xem lịch sử trả giá từ `Audit.Worker` và đóng phiên.

## 4. Danh sách REST API chính (`http://localhost:5064`)

| Phương thức | Endpoint | Mô tả |
| :---: | :--- | :--- |
| `POST` | `/auctions` | Tạo phiên đấu giá mới |
| `GET` | `/auctions` | Lấy danh sách toàn bộ phiên đấu giá |
| `POST` | `/auctions/{id}/bids` | Đặt giá mới cho phiên đấu giá |
| `GET` | `/auctions/{id}/bids` | Tra cứu lịch sử trả giá của phiên (từ `Audit.Worker`) |
| `POST` | `/auctions/{id}/close` | Đóng phiên đấu giá thủ công và xác định người thắng |
