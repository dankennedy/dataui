using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DataUi.Platforms.CloudflareD1;

internal sealed record D1Database(string Id, string Name);

/// <summary>Returns the token to send; the argument is true when the last one was rejected.</summary>
internal delegate Task<string> D1TokenProvider(bool refresh, CancellationToken cancellationToken);

/// <summary>The parts of Cloudflare's REST API that D1 connections use.</summary>
internal sealed class D1Client(HttpClient http, Uri baseAddress, D1TokenProvider tokens)
{
    private const int PageSize = 1000;

    /// <summary>The account to use when the connection names none: the only one the credential can see.</summary>
    public async Task<string> GetOnlyAccountAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "accounts?per_page=50", null, cancellationToken).ConfigureAwait(false);
        var accounts = response.RootElement.GetProperty("result").EnumerateArray()
            .Select(account => (Id: account.GetProperty("id").GetString()!, Name: account.GetProperty("name").GetString()))
            .ToList();
        return accounts switch
        {
            [var only] => only.Id,
            [] => throw new D1Exception("This credential cannot list accounts. Enter the account ID."),
            _ => throw new D1Exception($"This credential can use {accounts.Count} accounts. Enter the account ID of one: "
                + string.Join(", ", accounts.Select(account => $"{account.Name} ({account.Id})"))),
        };
    }

    public async Task<IReadOnlyList<D1Database>> GetDatabasesAsync(string account, string? name, CancellationToken cancellationToken)
    {
        var databases = new List<D1Database>();
        for (var page = 1; ; page++)
        {
            var path = $"accounts/{Uri.EscapeDataString(account)}/d1/database?page={page}&per_page={PageSize}"
                + (name is null ? string.Empty : $"&name={Uri.EscapeDataString(name)}");
            using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
            var before = databases.Count;
            databases.AddRange(response.RootElement.GetProperty("result").EnumerateArray()
                .Select(database => new D1Database(database.GetProperty("uuid").GetString()!, database.GetProperty("name").GetString()!)));
            if (databases.Count - before < PageSize)
            {
                return databases;
            }
        }
    }

    /// <summary>Runs one or more statements; the caller disposes the response, which backs the rows.</summary>
    public Task<JsonDocument> QueryAsync(string account, string database, string sql, IReadOnlyList<string> parameters, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("sql", sql);
            if (parameters.Count > 0)
            {
                writer.WriteStartArray("params");
                foreach (var parameter in parameters)
                {
                    writer.WriteStringValue(parameter);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        // /raw keeps duplicate column names and the columns of an empty result, which /query loses.
        return SendAsync(
            HttpMethod.Post, $"accounts/{Uri.EscapeDataString(account)}/d1/database/{Uri.EscapeDataString(database)}/raw", body.ToArray(), cancellationToken);
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, byte[]? body, CancellationToken cancellationToken)
    {
        var token = await tokens(false, cancellationToken).ConfigureAwait(false);
        try
        {
            return await SendAsync(method, path, body, token, cancellationToken).ConfigureAwait(false);
        }
        catch (D1Exception exception) when (exception.IsAuthenticationFailure)
        {
            // Rejected before it ran, so sending it again with a renewed token cannot run it twice.
            var renewed = await tokens(true, cancellationToken).ConfigureAwait(false);
            if (renewed == token)
            {
                throw;
            }

            return await SendAsync(method, path, body, renewed, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, byte[]? body, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(baseAddress, path));
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        catch (FormatException)
        {
            // Not chained: the framework's message repeats the value.
            throw new D1Exception("The API token has characters a token cannot hold; copy it again.");
        }

        if (body is not null)
        {
            request.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json", Encoding.UTF8.WebName) } };
        }

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var document = await JsonDocument.ParseAsync(content, default, cancellationToken).ConfigureAwait(false);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True)
            {
                return document;
            }

            using (document)
            {
                throw Failure(document.RootElement, response.StatusCode);
            }
        }
        catch (JsonException exception)
        {
            throw new D1Exception("Cloudflare's reply was not JSON; its API may be unavailable.", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new D1Exception($"Cloudflare could not be reached: {exception.Message}", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new D1Exception("Cloudflare did not answer in time. A statement that changes data may still have run.", exception);
        }
    }

    private static D1Exception Failure(JsonElement root, HttpStatusCode status)
    {
        var errors = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(error => $"{error.GetProperty("message").GetString()} (code {error.GetProperty("code")})").ToList()
            : [];
        var message = errors.Count > 0 ? string.Join(Environment.NewLine, errors) : $"HTTP status {(int)status}";
        return status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? new D1Exception($"Cloudflare refused the credential: {message}. It needs D1 read or edit permission on this account.", isAuthenticationFailure: true)
            : new D1Exception(message);
    }
}
