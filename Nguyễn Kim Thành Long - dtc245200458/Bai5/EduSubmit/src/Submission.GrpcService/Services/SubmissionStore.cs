using EduSubmit.Grpc;

namespace Submission.GrpcService.Services;

public class SubmissionStore
{
    private readonly object _lock = new();
    private readonly List<SubmissionReply> _submissions = new();
    private readonly List<(string StudentId, HistoryEvent Event)> _history = new();

    public SubmissionReply Create(CreateSubmissionRequest request)
    {
        var now = DateTime.UtcNow.ToString("O");
        var id = $"SUB-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

        var reply = new SubmissionReply
        {
            Id = id,
            StudentId = request.StudentId,
            StudentName = request.StudentName,
            AssignmentCode = request.AssignmentCode,
            FileUrl = request.FileUrl,
            Status = "Submitted",
            Score = 0,
            Feedback = string.Empty,
            SubmittedAt = now
        };

        var ev = new HistoryEvent
        {
            SubmissionId = id,
            AssignmentCode = request.AssignmentCode,
            Action = "Submitted",
            Detail = $"Nop bai {request.AssignmentCode}: {request.FileUrl}",
            Timestamp = now
        };

        lock (_lock)
        {
            _submissions.Add(reply);
            _history.Add((request.StudentId, ev));
        }

        return reply.Clone();
    }

    public SubmissionReply? GetById(string id)
    {
        lock (_lock)
        {
            return _submissions.FirstOrDefault(s => s.Id == id)?.Clone();
        }
    }

    public List<SubmissionReply> List(string? assignmentCode)
    {
        lock (_lock)
        {
            IEnumerable<SubmissionReply> query = _submissions;
            if (!string.IsNullOrWhiteSpace(assignmentCode))
            {
                query = query.Where(s => s.AssignmentCode.Equals(assignmentCode, StringComparison.OrdinalIgnoreCase));
            }
            return query.Select(s => s.Clone()).ToList();
        }
    }

    public SubmissionReply? Grade(string id, double score, string feedback)
    {
        lock (_lock)
        {
            var existing = _submissions.FirstOrDefault(s => s.Id == id);
            if (existing is null)
                return null;

            existing.Status = "Graded";
            existing.Score = score;
            existing.Feedback = feedback ?? string.Empty;

            _history.Add((existing.StudentId, new HistoryEvent
            {
                SubmissionId = existing.Id,
                AssignmentCode = existing.AssignmentCode,
                Action = "Graded",
                Detail = $"Diem: {score} - {existing.Feedback}",
                Timestamp = DateTime.UtcNow.ToString("O")
            }));

            return existing.Clone();
        }
    }

    public List<HistoryEvent> GetHistory(string studentId)
    {
        lock (_lock)
        {
            return _history
                .Where(h => h.StudentId.Equals(studentId, StringComparison.OrdinalIgnoreCase))
                .Select(h => h.Event.Clone())
                .ToList();
        }
    }
}
