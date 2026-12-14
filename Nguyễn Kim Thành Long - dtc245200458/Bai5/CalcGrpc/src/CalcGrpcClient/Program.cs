using CalcGrpc;
using Grpc.Core;
using Grpc.Net.Client;

var address = args.Length > 0 ? args[0] : "http://localhost:5200";
using var channel = GrpcChannel.ForAddress(address);
var client = new Calculator.CalculatorClient(channel);

Console.WriteLine("=== 1. GOI UNARY CO BAN ===");
var addReply = await client.AddAsync(new CalcRequest { A = 10, B = 20 });
Console.WriteLine($"Add(10, 20) = {addReply.Result}");

var subReply = await client.SubtractAsync(new CalcRequest { A = 10, B = 3 });
Console.WriteLine($"Subtract(10, 3) = {subReply.Result}");

var mulReply = await client.MultiplyAsync(new CalcRequest { A = 7, B = 8 });
Console.WriteLine($"Multiply(7, 8) = {mulReply.Result}");

var divReply = await client.DivideAsync(new CalcRequest { A = 100, B = 4 });
Console.WriteLine($"Divide(100, 4) = {divReply.Result}");

Console.WriteLine();
Console.WriteLine("=== 2. 3 CO CHE CHONG TREO & XU LY LOI ===");
try
{
    await client.DivideAsync(new CalcRequest { A = 10, B = 0 });
}
catch (RpcException ex)
{
    Console.WriteLine($"Divide(10, 0) -> {ex.StatusCode}: {ex.Status.Detail}");
}

try
{
    await client.AddAsync(
        new CalcRequest { A = 1, B = 2 },
        deadline: DateTime.UtcNow.AddMilliseconds(-1));
}
catch (RpcException ex)
{
    Console.WriteLine($"Add(1, 2) deadline -> {ex.StatusCode}: {ex.Status.Detail}");
}

try
{
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    await client.AddAsync(
        new CalcRequest { A = 3, B = 4 },
        cancellationToken: cts.Token);
}
catch (RpcException ex)
{
    Console.WriteLine($"Add(3, 4) cancel -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 3. SERVER STREAMING: BANG CUU CHUONG ===");
using (var call1 = client.MultiplicationTable(new TableRequest { Number = 7, DelayMs = 200 }))
{
    await foreach (var row in call1.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[Client] dong {row.Step}: {row.Line}");
    }
}

Console.WriteLine();
Console.WriteLine("=== 4. SERVER STREAMING VOI DEADLINE 700ms (CAT GIUA CHUNG) ===");
try
{
    using var call2 = client.MultiplicationTable(
        new TableRequest { Number = 9, DelayMs = 200 },
        deadline: DateTime.UtcNow.AddMilliseconds(700));
    await foreach (var row in call2.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[Client] dong {row.Step}: {row.Line}");
    }
}
catch (RpcException ex)
{
    Console.WriteLine($"MultiplicationTable(9) deadline -> {ex.StatusCode}: {ex.Status.Detail}");
}

Console.WriteLine();
Console.WriteLine("=== 5. SERVER STREAMING VOI THAM SO KHONG HOP LE ===");
try
{
    using var call3 = client.MultiplicationTable(new TableRequest { Number = 10, DelayMs = 100 });
    await foreach (var row in call3.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine($"[Client] dong {row.Step}: {row.Line}");
    }
}
catch (RpcException ex)
{
    Console.WriteLine($"MultiplicationTable(10) -> {ex.StatusCode}: {ex.Status.Detail}");
}
