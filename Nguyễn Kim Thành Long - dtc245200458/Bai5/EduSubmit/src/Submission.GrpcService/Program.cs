using Submission.GrpcService.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<SubmissionStore>();
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<SubmissionGrpcService>();
app.MapGet("/", () => "EduSubmit gRPC dang chay.");

app.Run();
