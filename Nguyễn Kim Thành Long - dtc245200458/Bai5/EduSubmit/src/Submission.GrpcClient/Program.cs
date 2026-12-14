using EduSubmit.Grpc;
using Grpc.Core;
using Grpc.Net.Client;

var address = args.Length > 0 ? args[0] : "http://localhost:5201";
using var channel = GrpcChannel.ForAddress(address);
var client = new SubmissionService.SubmissionServiceClient(channel);

Console.WriteLine("=== 1. CREATE SUBMISSION ===");
var sub1 = await client.CreateSubmissionAsync(new CreateSubmissionRequest
{
    StudentId = "dtc245200458",
    StudentName = "Nguyen Kim Thanh Long",
    AssignmentCode = "Bai4",
    FileUrl = "https://github.com/student/bai4.zip"
});
Console.WriteLine($"Tao thanh cong: {sub1.Id} | {sub1.StudentId} | {sub1.AssignmentCode} | {sub1.Status}");

var sub2 = await client.CreateSubmissionAsync(new CreateSubmissionRequest
{
    StudentId = "dtc245200458",
    StudentName = "Nguyen Kim Thanh Long",
    AssignmentCode = "Bai5",
    FileUrl = "https://github.com/student/bai5.zip"
});
Console.WriteLine($"Tao thanh cong: {sub2.Id} | {sub2.StudentId} | {sub2.AssignmentCode} | {sub2.Status}");

var sub3 = await client.CreateSubmissionAsync(new CreateSubmissionRequest
{
    StudentId = "dtc245200999",
    StudentName = "Tran Van B",
    AssignmentCode = "Bai5",
    FileUrl = "https://github.com/student/b-bai5.zip"
});
Console.WriteLine($"Tao thanh cong: {sub3.Id} | {sub3.StudentId} | {sub3.AssignmentCode} | {sub3.Status}");

try
{
    await client.CreateSubmissionAsync(new CreateSubmissionRequest
    {
        StudentId = "",
        StudentName = "Nguyen Kim Thanh Long",
        AssignmentCode = "Bai5",
        FileUrl = ""
    });
}
catch (RpcException ex)
{
    Console.WriteLine($"CreateSubmission rong -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 2. GET SUBMISSION ===");
var fetched = await client.GetSubmissionAsync(new GetSubmissionRequest { Id = sub1.Id });
Console.WriteLine($"Lay bai nop: {fetched.Id} | {fetched.StudentName} | {fetched.AssignmentCode} | {fetched.Status}");

try
{
    await client.GetSubmissionAsync(new GetSubmissionRequest { Id = "SUB-KHONGTONTAI" });
}
catch (RpcException ex)
{
    Console.WriteLine($"GetSubmission ID gia -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 3. GRADE SUBMISSION ===");
var graded = await client.GradeSubmissionAsync(new GradeSubmissionRequest
{
    Id = sub2.Id,
    Score = 9.5,
    Feedback = "Code sach, dung yeu cau gRPC."
});
Console.WriteLine($"Cham diem: {graded.Id} | Status={graded.Status} | Score={graded.Score} | Feedback={graded.Feedback}");

try
{
    await client.GradeSubmissionAsync(new GradeSubmissionRequest
    {
        Id = sub2.Id,
        Score = 12,
        Feedback = "Diem khong hop le"
    });
}
catch (RpcException ex)
{
    Console.WriteLine($"GradeSubmission diem 12 -> {ex.StatusCode}: {ex.Status.Detail}");
}

try
{
    await client.GradeSubmissionAsync(new GradeSubmissionRequest
    {
        Id = "SUB-KHONGTONTAI",
        Score = 8.0,
        Feedback = "Test"
    });
}
catch (RpcException ex)
{
    Console.WriteLine($"GradeSubmission ID gia -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 4. LIST SUBMISSIONS (STREAMING) ===");
using (var listCall = client.ListSubmissions(new ListSubmissionsRequest { AssignmentCode = "", DelayMs = 200 }))
{
    await foreach (var item in listCall.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[Client] {item.Id} | {item.StudentId} | {item.AssignmentCode} | {item.Status} | Score={item.Score}");
    }
}

Console.WriteLine();
Console.WriteLine("=== 5. LIST SUBMISSIONS VOI DEADLINE 350ms (CAT GIUA CHUNG) ===");
try
{
    using var listDeadlineCall = client.ListSubmissions(
        new ListSubmissionsRequest { AssignmentCode = "", DelayMs = 200 },
        deadline: DateTime.UtcNow.AddMilliseconds(350));
    await foreach (var item in listDeadlineCall.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[Client] {item.Id} | {item.StudentId} | {item.AssignmentCode}");
    }
}
catch (RpcException ex)
{
    Console.WriteLine($"ListSubmissions deadline -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 6. BT1: GET SUBMISSION HISTORY (dtc245200458) ===");
using (var historyCall = client.GetSubmissionHistory(new HistoryRequest { StudentId = "dtc245200458" }))
{
    await foreach (var ev in historyCall.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[History] {ev.Timestamp} | {ev.SubmissionId} | {ev.AssignmentCode} | {ev.Action} | {ev.Detail}");
    }
}
