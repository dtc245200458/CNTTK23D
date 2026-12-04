using System.Net.Http.Json;
using System.Text.Json;

var baseUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5200";
using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

Console.WriteLine($"Ket noi toi BookGraphqlApi tai: {baseUrl}");
Console.WriteLine(new string('=', 60));

var compactQuery = """
    query {
      books {
        id
        title
      }
    }
    """;

var fullQuery = """
    query {
      books {
        id
        title
        author
        year
        genre
      }
    }
    """;

var invalidQuery = """
    query {
      books {
        id
        price
      }
    }
    """;

await SendQueryAsync(http, "1. Truy van rut gon (id, title)", compactQuery);
await SendQueryAsync(http, "2. Truy van day du (id, title, author, year, genre)", fullQuery);
await SendQueryAsync(http, "3. Truy van loi (id, price)", invalidQuery);

static async Task SendQueryAsync(HttpClient http, string label, string query)
{
    Console.WriteLine($"\n[{label}]");
    try
    {
        var response = await http.PostAsJsonAsync("/graphql", new { query });
        var rawJson = await response.Content.ReadAsStringAsync();

        Console.WriteLine($"HTTP Status: {(int)response.StatusCode} {response.StatusCode}");

        if (!response.IsSuccessStatusCode)
        {
            var errorResult = JsonSerializer.Deserialize<GraphqlClientResponse>(
                rawJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (errorResult?.Errors is { Length: > 0 })
            {
                Console.WriteLine($"Errors: {string.Join(" | ", errorResult.Errors)}");
            }
            else
            {
                Console.WriteLine($"Raw error body: {rawJson}");
            }

            return;
        }

        var result = JsonSerializer.Deserialize<GraphqlClientResponse>(
            rawJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        if (result?.Data is JsonElement dataElement)
        {
            var pretty = JsonSerializer.Serialize(
                dataElement,
                new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(pretty);
        }
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($"Loi ket noi (HttpRequestException): {ex.Message}");
    }
}

sealed record GraphqlClientResponse(JsonElement? Data, string[]? Errors);
