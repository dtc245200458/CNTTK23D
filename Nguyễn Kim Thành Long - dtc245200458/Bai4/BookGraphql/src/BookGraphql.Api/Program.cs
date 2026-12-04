using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var books = new List<Book>
{
    new(1, "C# in Depth", "Jon Skeet", 2019, "Programming"),
    new(2, "Designing Data-Intensive Applications", "Martin Kleppmann", 2017, "Architecture"),
    new(3, "Clean Architecture", "Robert C. Martin", 2017, "Architecture"),
    new(4, "Distributed Systems", "Maarten van Steen", 2023, "Distributed"),
    new(5, "ASP.NET Core in Action", "Andrew Lock", 2023, "Web")
};

app.MapGet("/", () => Results.Ok(new
{
    service = "BookGraphqlApi",
    graphqlEndpoint = "/graphql"
}));

app.MapPost("/graphql", (GraphqlRequest request) =>
{
    var response = ExecuteQuery(request.Query, books);
    return response.HasErrors ? Results.BadRequest(response) : Results.Ok(response);
});

app.Run();

static List<string>? ParseBookFields(string query)
{
    var normalized = Regex.Replace(query, @"\s+", " ").Trim();
    var match = Regex.Match(
        normalized,
        @"^(?:query\s*\{\s*)?books\s*\{\s*(?<fields>[A-Za-z\s]+?)\s*\}(?:\s*\})?$",
        RegexOptions.CultureInvariant);

    if (!match.Success)
    {
        return null;
    }

    return match.Groups["fields"].Value
        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal)
        .ToList();
}

static GraphqlResponse ExecuteQuery(string? query, List<Book> books)
{
    if (string.IsNullOrWhiteSpace(query))
    {
        return new GraphqlResponse(null, ["Truy van GraphQL khong duoc rong."]);
    }

    var fields = ParseBookFields(query);
    if (fields is null || fields.Count == 0)
    {
        return new GraphqlResponse(null, ["Truy van can co dang: query { books { id title } }."]);
    }

    var supportedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "id", "title", "author", "year", "genre"
    };

    var unsupported = fields.Where(f => !supportedFields.Contains(f)).ToList();
    if (unsupported.Count > 0)
    {
        return new GraphqlResponse(
            null,
            [$"Truong khong ho tro: {string.Join(", ", unsupported)}. Cac truong ho tro: id, title, author, year, genre"]);
    }

    var shapedBooks = books.Select(book => ShapeBook(book, fields)).ToList();
    var data = new Dictionary<string, object?>
    {
        ["books"] = shapedBooks
    };

    return new GraphqlResponse(data, null);
}

static Dictionary<string, object?> ShapeBook(Book book, List<string> fields)
{
    var result = new Dictionary<string, object?>(StringComparer.Ordinal);
    foreach (var field in fields)
    {
        result[field] = field switch
        {
            "id" => book.Id,
            "title" => book.Title,
            "author" => book.Author,
            "year" => book.Year,
            "genre" => book.Genre,
            _ => null
        };
    }

    return result;
}

record Book(int Id, string Title, string Author, int Year, string Genre);

record GraphqlRequest(string? Query);

sealed record GraphqlResponse(Dictionary<string, object?>? Data, string[]? Errors)
{
    [JsonIgnore]
    public bool HasErrors => Errors is { Length: > 0 };
}
