using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Account.Services;

public sealed class AccountProfile
{
    public string? Username { get; init; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; init; }
    public bool EmailVerified { get; init; }
    public Dictionary<string, string[]> Attributes { get; init; } = [];

    public string? Attribute(string name) => Attributes.GetValueOrDefault(name)?.FirstOrDefault();

    [JsonIgnore]
    public bool HasPhone => !string.IsNullOrWhiteSpace(Attribute("phoneNumber"));

    [JsonIgnore]
    public bool PasswordLocked => string.Equals(Attribute("passwordChangeDisabled"), "true", StringComparison.OrdinalIgnoreCase);
}

public sealed class AccountClient(HttpClient client)
{
    public async Task<AccountProfile> ReadAsync(string token, CancellationToken cancellation)
    {
        using var request = Request(HttpMethod.Get, "?userProfileMetadata=false", token);
        using var response = await client.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AccountProfile>(cancellation)
            ?? throw new InvalidDataException("Пустой ответ Keycloak Account API.");
    }

    public async Task SaveAsync(string token, AccountProfile profile, CancellationToken cancellation)
    {
        using var request = Request(HttpMethod.Post, "", token);
        request.Content = JsonContent.Create(profile);
        using var response = await client.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token) =>
        new(method, path) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };
}