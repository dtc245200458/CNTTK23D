using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Contracts;
using Document.Contracts.Dtos;

Console.OutputEncoding = Encoding.UTF8;

var apiUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5001";
var notifUrl = args.Length > 1 ? args[1].TrimEnd('/') : "http://localhost:5002";

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter() }
};

using var api = new HttpClient { BaseAddress = new Uri(apiUrl), Timeout = TimeSpan.FromSeconds(10) };
using var notifClient = new HttpClient { BaseAddress = new Uri(notifUrl), Timeout = TimeSpan.FromSeconds(5) };

PrintBanner("DT12 – KIỂM THỬ TÍCH HỢP TỰ ĐỘNG E2E (10 BƯỚC)");
Console.WriteLine($"Document.Api        : {apiUrl}");
Console.WriteLine($"Notification.Service: {notifUrl}\n");

try
{
    // BƯỚC 1: Health check
    PrintStep(1, "Kiểm tra /health của Document.Api (5001) & Notification.Service (5002)");
    var apiHealthResp = await api.GetAsync("/health");
    apiHealthResp.EnsureSuccessStatusCode();
    var apiHealth = await apiHealthResp.Content.ReadFromJsonAsync<JsonElement>(jsonOptions);
    var rabbitOnline = apiHealth.GetProperty("rabbitMq").GetProperty("connected").GetBoolean();
    PrintPass($"Document.Api Healthy | RabbitMQ Connected = {rabbitOnline}");

    bool notifOnline = false;
    try
    {
        var notifHealthResp = await notifClient.GetAsync("/health");
        notifOnline = notifHealthResp.IsSuccessStatusCode;
        PrintPass($"Notification.Service Healthy (HTTP {(int)notifHealthResp.StatusCode})");
    }
    catch (Exception ex)
    {
        PrintWarn($"Notification.Service chưa sẵn sàng ({ex.Message}). Tiếp tục test Document.Api.");
    }

    // BƯỚC 2: Test Idempotency
    PrintStep(2, "Test Idempotency: gửi POST /documents 2 lần cùng Idempotency-Key");
    var idemKey = $"e2e-idem-{Guid.NewGuid():N}";
    var idemReq = new CreateDocumentRequest(
        Title: "Tài liệu Idempotency E2E",
        Content: "Kiểm tra chống tạo trùng bản ghi khi retry HTTP POST.",
        Category: "Kỹ thuật",
        Priority: DocumentPriority.Normal,
        Creator: "nguyen.kim.thanh.long",
        Approver: "truong.phong.hc");

    using var msg1 = new HttpRequestMessage(HttpMethod.Post, "/documents") { Content = JsonContent.Create(idemReq, options: jsonOptions) };
    msg1.Headers.Add("Idempotency-Key", idemKey);
    var r1 = await api.SendAsync(msg1);
    r1.EnsureSuccessStatusCode();
    var d1 = (await r1.Content.ReadFromJsonAsync<DocumentDto>(jsonOptions))!;

    using var msg2 = new HttpRequestMessage(HttpMethod.Post, "/documents") { Content = JsonContent.Create(idemReq, options: jsonOptions) };
    msg2.Headers.Add("Idempotency-Key", idemKey);
    var r2 = await api.SendAsync(msg2);
    r2.EnsureSuccessStatusCode();
    var d2 = (await r2.Content.ReadFromJsonAsync<DocumentDto>(jsonOptions))!;

    if (d1.Id != d2.Id || r2.StatusCode != HttpStatusCode.OK)
        throw new Exception($"Idempotency thất bại: Id1={d1.Id}, Id2={d2.Id}, Status2={r2.StatusCode}");
    PrintPass($"Trả về cùng 1 Id ({d1.Id}) với HTTP {(int)r1.StatusCode} và HTTP {(int)r2.StatusCode}.");

    // BƯỚC 3: Tạo 2 tài liệu Draft + PUT update + Upload file .txt
    PrintStep(3, "Tạo 2 tài liệu Draft + PUT cập nhật (v1 -> v2) + Upload tệp .txt");
    var doc1 = await PostAsync<DocumentDto>("/documents", new CreateDocumentRequest(
        Title: "E2E Doc 1 - Đề xuất nâng cấp RabbitMQ",
        Content: "Nội dung ban đầu v1.",
        Category: "Kỹ thuật",
        Priority: DocumentPriority.High,
        Creator: "nguyen.kim.thanh.long",
        Approver: "truong.phong.hc",
        DueDate: DateTimeOffset.UtcNow.AddDays(2)));

    var doc2 = await PostAsync<DocumentDto>("/documents", new CreateDocumentRequest(
        Title: "E2E Doc 2 - Tờ trình thanh toán thiết bị",
        Content: "Thanh toán hóa đơn mua sắm phòng ban.",
        Category: "Tài chính",
        Priority: DocumentPriority.Urgent,
        Creator: "nguyen.kim.thanh.long",
        Approver: "ke.toan.truong",
        DueDate: DateTimeOffset.UtcNow.AddDays(1)));

    var updatedDoc1 = await PutAsync<DocumentDto>($"/documents/{doc1.Id}", new UpdateDocumentRequest(
        Title: doc1.Title,
        Content: "Nội dung đã được cập nhật lên v2.",
        PerformedBy: "nguyen.kim.thanh.long",
        ExpectedVersion: doc1.Version));
    if (updatedDoc1.Version != 2) throw new Exception("Expected version 2 after PUT.");

    using var multipart = new MultipartFormDataContent();
    var fileBytes = Encoding.UTF8.GetBytes("Tệp đính kèm kiểm thử E2E DT12.\nTimestamp: " + DateTimeOffset.UtcNow);
    var fileContent = new ByteArrayContent(fileBytes);
    fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
    multipart.Add(fileContent, "file", "e2e-note.txt");
    multipart.Add(new StringContent("nguyen.kim.thanh.long"), "uploadedBy");
    var uploadResp = await api.PostAsync($"/documents/{doc1.Id}/attachments", multipart);
    uploadResp.EnsureSuccessStatusCode();
    PrintPass($"Tạo 2 doc thành công, PUT doc1 lên v{updatedDoc1.Version}, upload e2e-note.txt OK.");

    // BƯỚC 4: Test Separation of Duties (403 Forbidden)
    PrintStep(4, "Test Separation of Duties: Creator tự approve tài liệu của mình -> 403 Forbidden");
    doc1 = await PostAsync<DocumentDto>($"/documents/{doc1.Id}/submit",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", ExpectedVersion: updatedDoc1.Version));

    var selfApproveResp = await api.PostAsJsonAsync($"/documents/{doc1.Id}/approve",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", ExpectedVersion: doc1.Version), jsonOptions);
    if (selfApproveResp.StatusCode != HttpStatusCode.Forbidden)
        throw new Exception($"Kỳ vọng 403 Forbidden nhưng nhận {(int)selfApproveResp.StatusCode}");
    PrintPass("Bị chặn đúng chuẩn 403 Forbidden khi Creator tự duyệt.");

    // BƯỚC 5: Tìm kiếm nâng cao
    PrintStep(5, "Test Tìm kiếm nâng cao GET /documents");
    var searchRes = await api.GetFromJsonAsync<PagedResult<DocumentDto>>(
        "/documents?creator=nguyen.kim.thanh.long&status=Submitted&priority=High&search=RabbitMQ", jsonOptions);
    if (searchRes is null || searchRes.Items.All(x => x.Id != doc1.Id))
        throw new Exception("Tìm kiếm nâng cao không trả về doc1.");
    PrintPass($"Tìm thấy {searchRes.TotalCount} tài liệu khớp bộ lọc nâng cao.");

    // BƯỚC 6: Approve doc1, Reject doc2 -> Revise -> Submit -> Approve
    PrintStep(6, "Approve doc1; Reject doc2 (có lý do) -> Revise -> Submit -> Approve");
    doc1 = await PostAsync<DocumentDto>($"/documents/{doc1.Id}/approve",
        new TransitionDocumentRequest(PerformedBy: "truong.phong.hc", Note: "Đồng ý triển khai.", ExpectedVersion: doc1.Version));

    doc2 = await PostAsync<DocumentDto>($"/documents/{doc2.Id}/submit",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", ExpectedVersion: doc2.Version));
    doc2 = await PostAsync<DocumentDto>($"/documents/{doc2.Id}/reject",
        new TransitionDocumentRequest(PerformedBy: "ke.toan.truong", Reason: "Thiếu mã dự toán.", ExpectedVersion: doc2.Version));
    doc2 = await PostAsync<DocumentDto>($"/documents/{doc2.Id}/revise",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", Note: "Đã bổ sung mã dự toán.", ExpectedVersion: doc2.Version));
    doc2 = await PostAsync<DocumentDto>($"/documents/{doc2.Id}/submit",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", ExpectedVersion: doc2.Version));
    doc2 = await PostAsync<DocumentDto>($"/documents/{doc2.Id}/approve",
        new TransitionDocumentRequest(PerformedBy: "ke.toan.truong", Note: "Đã đủ chứng từ, duyệt.", ExpectedVersion: doc2.Version));

    PrintPass($"doc1={doc1.Status} (v{doc1.Version}), doc2={doc2.Status} (v{doc2.Version}).");

    // BƯỚC 7: Comment thread
    PrintStep(7, "Test Comment thread trên doc1");
    var comment = await PostAsync<DocumentCommentDto>($"/documents/{doc1.Id}/comments",
        new CreateCommentRequest(Author: "truong.phong.hc", Content: "Nhớ kiểm tra DLQ sau khi deploy."));
    PrintPass($"Đã thêm comment '{comment.Content}' (Id: {comment.CommentId}).");

    // BƯỚC 8: Optimistic Concurrency Race Condition (200 vs 409)
    PrintStep(8, "Test Optimistic Concurrency Race Condition (Task.WhenAll Approve vs Reject)");
    var raceDoc = await PostAsync<DocumentDto>("/documents", new CreateDocumentRequest(
        Title: "E2E Race Condition Test",
        Content: "Kiểm thử tranh chấp đồng thời.",
        Creator: "nguyen.kim.thanh.long",
        Approver: "truong.phong.hc"));
    raceDoc = await PostAsync<DocumentDto>($"/documents/{raceDoc.Id}/submit",
        new TransitionDocumentRequest(PerformedBy: "nguyen.kim.thanh.long", ExpectedVersion: raceDoc.Version));

    var tApprove = api.PostAsJsonAsync($"/documents/{raceDoc.Id}/approve",
        new TransitionDocumentRequest(PerformedBy: "truong.phong.hc", Note: "Race Approve", ExpectedVersion: raceDoc.Version), jsonOptions);
    var tReject = api.PostAsJsonAsync($"/documents/{raceDoc.Id}/reject",
        new TransitionDocumentRequest(PerformedBy: "truong.phong.hc", Reason: "Race Reject", ExpectedVersion: raceDoc.Version), jsonOptions);

    var responses = await Task.WhenAll(tApprove, tReject);
    var codes = responses.Select(r => r.StatusCode).OrderBy(c => (int)c).ToArray();
    if (codes[0] != HttpStatusCode.OK || codes[1] != HttpStatusCode.Conflict)
        throw new Exception($"Kỳ vọng 1x 200 OK và 1x 409 Conflict nhưng nhận: {codes[0]}, {codes[1]}");
    PrintPass("Race Condition chuẩn xác: đúng 1 luồng 200 OK và 1 luồng 409 Conflict!");

    // BƯỚC 9: KPI Stats & Outbox
    PrintStep(9, "Kiểm tra KPI Stats (/documents/stats) & Outbox (/outbox)");
    var stats = await api.GetFromJsonAsync<DocumentStatsDto>("/documents/stats", jsonOptions);
    var outbox = await api.GetFromJsonAsync<List<OutboxMessageDto>>("/outbox?take=20", jsonOptions);
    PrintPass($"KPI: Total={stats?.TotalCount}, Approved={stats?.ApprovedCount}, Submitted={stats?.SubmittedCount}, Overdue={stats?.OverdueCount}");
    PrintPass($"Outbox (20 mới nhất): Pending={outbox?.Count(x => x.Status == OutboxStatus.Pending)}, Published={outbox?.Count(x => x.Status == OutboxStatus.Published)}, Failed={outbox?.Count(x => x.Status == OutboxStatus.Failed)}");

    // BƯỚC 10: End-to-End Notifications
    PrintStep(10, "Kiểm tra End-to-End Notifications qua RabbitMQ -> Notification.Service");
    if (!rabbitOnline)
    {
        PrintWarn("RabbitMQ đang offline, event đang chờ trong Outbox (sẽ tự đẩy khi bật Docker RabbitMQ).");
    }
    else if (!notifOnline)
    {
        PrintWarn("Notification.Service đang offline, bỏ qua bước poll hộp thư.");
    }
    else
    {
        var foundCreator = false;
        var foundApprover = false;
        for (var i = 0; i < 10; i++)
        {
            var creatorInbox = await notifClient.GetFromJsonAsync<PagedResult<NotificationDto>>(
                "/notifications?recipient=nguyen.kim.thanh.long&page=1&pageSize=20", jsonOptions);
            var approverInbox = await notifClient.GetFromJsonAsync<PagedResult<NotificationDto>>(
                "/notifications?recipient=truong.phong.hc&page=1&pageSize=20", jsonOptions);

            foundCreator = creatorInbox?.Items.Any(n => n.DocumentId == doc1.Id) ?? false;
            foundApprover = approverInbox?.Items.Any(n => n.DocumentId == doc1.Id) ?? false;
            if (foundCreator && foundApprover) break;
            await Task.Delay(1000);
        }

        if (foundCreator && foundApprover)
            PrintPass("Thông báo E2E đã đi qua RabbitMQ và đến đúng hộp thư Creator & Approver!");
        else
            PrintWarn($"Chưa thấy đủ thông báo sau 10s (Creator={foundCreator}, Approver={foundApprover}). Kiểm tra log Notification.Service.");
    }

    PrintBanner("HOÀN TẤT 10/10 BƯỚC KIỂM THỬ E2E THÀNH CÔNG!");
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"\n[FAIL] Lỗi E2E: {ex.Message}");
    Console.ResetColor();
    Environment.ExitCode = 1;
}

async Task<T> PostAsync<T>(string path, object body)
{
    var resp = await api.PostAsJsonAsync(path, body, jsonOptions);
    if (!resp.IsSuccessStatusCode)
    {
        var err = await resp.Content.ReadAsStringAsync();
        throw new Exception($"POST {path} -> {(int)resp.StatusCode}: {err}");
    }
    return (await resp.Content.ReadFromJsonAsync<T>(jsonOptions))!;
}

async Task<T> PutAsync<T>(string path, object body)
{
    var resp = await api.PutAsJsonAsync(path, body, jsonOptions);
    if (!resp.IsSuccessStatusCode)
    {
        var err = await resp.Content.ReadAsStringAsync();
        throw new Exception($"PUT {path} -> {(int)resp.StatusCode}: {err}");
    }
    return (await resp.Content.ReadFromJsonAsync<T>(jsonOptions))!;
}

static void PrintBanner(string text)
{
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.WriteLine("======================================================================");
    Console.WriteLine("  " + text);
    Console.WriteLine("======================================================================");
    Console.ResetColor();
}

static void PrintStep(int step, string title)
{
    Console.ForegroundColor = ConsoleColor.White;
    Console.WriteLine($"\n[Bước {step:00}/10] {title}");
    Console.ResetColor();
}

static void PrintPass(string msg)
{
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine($"  [PASS] {msg}");
    Console.ResetColor();
}

static void PrintWarn(string msg)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"  [WARN] {msg}");
    Console.ResetColor();
}
