using EduSubmit.Grpc;
using Grpc.Core;

namespace Submission.GrpcService.Services;

public class SubmissionGrpcService : SubmissionService.SubmissionServiceBase
{
    private readonly SubmissionStore _store;

    public SubmissionGrpcService(SubmissionStore store)
    {
        _store = store;
    }

    public override Task<SubmissionReply> CreateSubmission(
        CreateSubmissionRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.StudentId) ||
            string.IsNullOrWhiteSpace(request.AssignmentCode) ||
            string.IsNullOrWhiteSpace(request.FileUrl))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Thieu thong tin bat buoc (student_id, assignment_code, file_url)."));
        }

        var created = _store.Create(request);
        Console.WriteLine($"[Server] tao bai nop {created.Id} cho {created.StudentId} ({created.AssignmentCode})");
        return Task.FromResult(created);
    }

    public override Task<SubmissionReply> GetSubmission(
        GetSubmissionRequest request,
        ServerCallContext context)
    {
        var found = _store.GetById(request.Id);
        if (found is null)
            throw new RpcException(new Status(StatusCode.NotFound, $"Khong tim thay bai nop {request.Id}."));

        return Task.FromResult(found);
    }

    public override async Task ListSubmissions(
        ListSubmissionsRequest request,
        IServerStreamWriter<SubmissionReply> responseStream,
        ServerCallContext context)
    {
        var items = _store.List(request.AssignmentCode);
        var delayMs = request.DelayMs > 0 ? request.DelayMs : 150;

        foreach (var item in items)
        {
            await responseStream.WriteAsync(item);
            Console.WriteLine($"[Server] gui bai nop {item.Id} ({item.StudentId} - {item.AssignmentCode})");
            await Task.Delay(delayMs, context.CancellationToken);
        }
    }

    public override Task<SubmissionReply> GradeSubmission(
        GradeSubmissionRequest request,
        ServerCallContext context)
    {
        if (request.Score < 0 || request.Score > 10)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Diem phai nam trong khoang 0 den 10."));

        var graded = _store.Grade(request.Id, request.Score, request.Feedback);
        if (graded is null)
            throw new RpcException(new Status(StatusCode.NotFound, $"Khong tim thay bai nop {request.Id}."));

        Console.WriteLine($"[Server] cham diem {graded.Id}: {graded.Score}");
        return Task.FromResult(graded);
    }

    public override async Task GetSubmissionHistory(
        HistoryRequest request,
        IServerStreamWriter<HistoryEvent> responseStream,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.StudentId))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "student_id khong duoc rong."));

        var events = _store.GetHistory(request.StudentId);
        foreach (var ev in events)
        {
            await responseStream.WriteAsync(ev);
            Console.WriteLine($"[Server] gui lich su {ev.SubmissionId} ({ev.Action})");
            await Task.Delay(100, context.CancellationToken);
        }
    }
}
