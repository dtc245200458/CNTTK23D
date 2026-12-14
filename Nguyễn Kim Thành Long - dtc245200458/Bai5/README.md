# Bài 5: Giao tiếp giữa các dịch vụ với gRPC

- **Họ và tên:** Nguyễn Kim Thành Long
- **Mã sinh viên:** dtc245200458
- **Lớp:** CNTT K23D

---

## 1. Mục tiêu & Kiến trúc hệ thống

Xây dựng hai hệ thống dịch vụ nội bộ giao tiếp qua giao thức **gRPC (HTTP/2 + Protocol Buffers)** trên nền tảng **.NET 10**:
1. **Phần 2 (`CalcGrpc` — cổng `5200`):** Dịch vụ tính toán hỗ trợ Unary RPC (cộng, trừ, nhân, chia kèm xử lý lỗi chia cho 0) và Server Streaming RPC (xuất từng dòng bảng cửu chương theo thời gian thực, hỗ trợ ngắt bằng Deadline và kiểm tra tham số đầu vào).
2. **Phần 3 (`EduSubmit` — cổng `5201`):** Dịch vụ quản lý nộp và chấm bài tập trực tuyến (`SubmissionService`), áp dụng cơ chế *Contract-First*, lưu trữ trạng thái an toàn đa luồng (`ConcurrentDictionary`), phân quyền bằng Metadata (`x-role`), xử lý lỗi nghiệp vụ bằng `RpcException`, truyền luồng danh sách bài nộp (`ListSubmissions`) và mở rộng tính năng truy xuất lịch sử trạng thái bài nộp của sinh viên (`GetSubmissionHistory` — Bài tập 1).

---

## 2. Kết quả thực hiện Phần 2: Dịch vụ `CalcGrpc`

### 2.1. Định nghĩa hợp đồng `calculator.proto` và sinh mã tự động
- Khai báo `syntax = "proto3";`, namespace `CalcGrpc` và dịch vụ `Calculator` gồm 4 phương thức Unary (`Add`, `Subtract`, `Multiply`, `Divide`) cùng 1 phương thức Server Streaming (`MultiplicationTable`).
- Biên dịch dự án thành công (`Build succeeded`), trình biên dịch `Grpc.Tools` tự động sinh mã lớp nền `CalculatorBase` cho Service và `CalculatorClient` cho Client.

![Hợp đồng calculator.proto và kết quả build](CalcGrpc/anh/calc-b1-b3-proto-build.png)

### 2.2. Chạy kiểm thử đồng thời Service & Client (cổng `5200`)
- **Unary RPC:** Các phép tính cơ bản trả về kết quả chính xác; phép chia cho `0` trả về mã lỗi `StatusCode.InvalidArgument`.
- **Server Streaming RPC (`MultiplicationTable`):** Client nhận lần lượt từng dòng bảng cửu chương ngay khi Server `WriteAsync`. Khi đặt `Deadline` ngắn (`700ms`), luồng tự động ngắt giữa chừng với mã lỗi `StatusCode.DeadlineExceeded`; khi truyền số ngoài khoảng `1..9`, Server từ chối với `StatusCode.InvalidArgument`.

![Chạy song song CalcGrpcService và CalcGrpcClient](CalcGrpc/anh/calc-b6-b8-chay-2-cua-so.png)

### 2.3. Kiểm chứng giao thức HTTP/2 độc quyền
- Khi dùng trình duyệt web (gửi yêu cầu `HTTP/1.x`) truy cập trực tiếp vào `http://localhost:5200`, máy chủ Kestrel từ chối kết nối với thông báo `An HTTP/1.x request was sent to an HTTP/2 only endpoint`, chứng minh endpoint gRPC chỉ chấp nhận giao thức HTTP/2.

![Kiểm chứng HTTP/2 trên trình duyệt](CalcGrpc/anh/calc-phathu.png)

---

## 3. Kết quả thực hiện Phần 3: Hệ thống `EduSubmit` & Bài tập mở rộng

### 3.1. Định nghĩa hợp đồng `submission.proto` và sinh mã tự động
- Định nghĩa các bản tin `CreateSubmissionRequest`, `GetSubmissionRequest`, `ListSubmissionsRequest`, `GradeSubmissionRequest`, `SubmissionReply`, `HistoryRequest`, `HistoryEvent` và dịch vụ `SubmissionService`.
- Biên dịch toàn bộ solution `EduSubmit` thành công với 0 lỗi.

![Hợp đồng submission.proto và kết quả build](EduSubmit/anh/edu-b1-b3-proto-build.png)

### 3.2. Kiểm thử toàn bộ kịch bản nghiệp vụ & Streaming (cổng `5201`)
- **Nộp bài (`CreateSubmission`) & Tra cứu (`GetSubmission`):** Tạo mới bài nộp với trạng thái mặc định `Submitted`, trả về mã `SUB-...`; tra cứu mã không tồn tại ném lỗi `StatusCode.NotFound`.
- **Chấm điểm (`GradeSubmission`) & Phân quyền Metadata:** Gửi kèm header `x-role: teacher` cập nhật thành công điểm số và trạng thái `Graded`; gửi với vai trò `student` bị từ chối với `StatusCode.PermissionDenied`; điểm ngoài dải `0..10` bị từ chối với `StatusCode.OutOfRange`.
- **Truyền luồng danh sách (`ListSubmissions`):** Nhận danh sách bài nộp theo thời gian thực và kiểm chứng cơ chế ngắt luồng khi vượt quá `Deadline` (`350ms`).

![Chạy song song Submission.GrpcService và Client](EduSubmit/anh/edu-b6-b8-chay-2-cua-so.png)

### 3.3. Bài tập 1: Truy xuất lịch sử thay đổi trạng thái (`GetSubmissionHistory`)
- Bổ sung trường lưu vết lịch sử (`ConcurrentQueue<HistoryEvent>`) trong `SubmissionStore` để ghi nhận mọi sự kiện `Submitted` và `Graded` kèm dấu thời gian UTC (`Timestamp`).
- Triển khai RPC Server Streaming `GetSubmissionHistory(HistoryRequest) returns (stream HistoryEvent)` phát tuần tự toàn bộ lịch sử bài nộp của sinh viên `dtc245200458` về Client.

![Kết quả chạy GetSubmissionHistory của sinh viên dtc245200458](EduSubmit/anh/edu-bt1-history.png)

---

## 4. Trả lời câu hỏi tự kiểm tra

1. **Vì sao gRPC yêu cầu HTTP/2 thay vì HTTP/1.1?**
   - HTTP/2 hỗ trợ ghép kênh (*multiplexing*) nhiều luồng dữ liệu hai chiều song song trên cùng một kết nối TCP mà không bị nghẽn cổ chai (*Head-of-Line Blocking*), nén tiêu đề bằng HPACK và truyền khung dữ liệu nhị phân (*binary framing*), đáp ứng yêu cầu truyền tải hiệu năng cao và streaming của gRPC.
2. **Tại sao nên thiết kế hợp đồng `.proto` trước rồi mới sinh mã (Contract-First)?**
   - Tệp `.proto` đóng vai trò nguồn chân lý duy nhất (*Single Source of Truth*) về kiểu dữ liệu và chữ ký hàm giữa các nhóm phát triển; việc sinh mã tự động giúp loại bỏ sai lệch định dạng gói tin, đảm bảo tương thích ngược/xuôi thông qua số hiệu trường (*field number*) và hỗ trợ đa ngôn ngữ lập trình.
3. **Khi nào nên dùng gRPC thay vì REST/JSON trong kiến trúc Microservices?**
   - Nên dùng gRPC cho giao tiếp nội bộ giữa các microservice cần độ trễ thấp, thông lượng lớn, hợp đồng kiểu dữ liệu chặt chẽ hoặc cần truyền luồng dữ liệu liên tục (Server/Client/Bidirectional Streaming); trong khi REST/JSON phù hợp hơn cho API công khai hướng tới trình duyệt web hoặc đối tác bên ngoài.
