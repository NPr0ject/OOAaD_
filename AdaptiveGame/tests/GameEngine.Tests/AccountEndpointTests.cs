using System.Net;
using System.Net.Http.Json;
using GameEngine.Http;
using Microsoft.Data.Sqlite;

namespace GameEngine.Tests;

public sealed class AccountEndpointTests
{
    [Fact]
    public async Task Registration_survives_restart_and_me_requires_the_current_session()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-accounts-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        string[] args = ["--accounts", "--Accounts:DatabasePath", databasePath, "--urls", "http://127.0.0.1:0"];
        const string email = "player@example.test";
        const string password = "Strong-Test-42!";
        AccountView original;
        var cookies = new CookieContainer();
        try
        {
            await using (var app = await AccountHttp.BuildAsync(args))
            {
                await app.StartAsync();
                using var http = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
                    { BaseAddress = new Uri(Assert.Single(app.Urls)) };
                using var anonymous = await http.GetAsync("/api/accounts/me");
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
                await ExpectPost(http, "register", email, "Short-42!", HttpStatusCode.BadRequest);
                await ExpectPost(http, "register", email, password, HttpStatusCode.Created);
                await ExpectPost(http, "register", email.ToUpperInvariant(), password, HttpStatusCode.BadRequest);
                await ExpectPost(http, "login", email, "incorrect", HttpStatusCode.Unauthorized);
                Assert.Empty(cookies.GetCookies(http.BaseAddress));
                await ExpectPost(http, "login", email, password, HttpStatusCode.NoContent);
                Assert.True(Assert.Single(cookies.GetCookies(http.BaseAddress).Cast<Cookie>()).HttpOnly);
                original = Assert.IsType<AccountView>(
                    await http.GetFromJsonAsync<AccountView>("/api/accounts/me?email=another@example.test"));
                Assert.Equal(email, original.Email);
                Assert.False(string.IsNullOrWhiteSpace(original.Id));
                await app.StopAsync();
            }

            Assert.True(File.Exists(databasePath));
            await using (var restarted = await AccountHttp.BuildAsync(args))
            {
                await restarted.StartAsync();
                using var http = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
                    { BaseAddress = new Uri(Assert.Single(restarted.Urls)) };
                using var expired = await http.GetAsync("/api/accounts/me");
                Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
                await ExpectPost(http, "login", email, password, HttpStatusCode.NoContent);
                Assert.Equal(original, await http.GetFromJsonAsync<AccountView>("/api/accounts/me"));
                await restarted.StopAsync();
            }
        }
        finally
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
            SqliteConnection.ClearPool(connection);
            File.Delete(databasePath);
            directory.Delete();
        }
    }

    private static async Task ExpectPost(HttpClient http, string route, string email, string password, HttpStatusCode status)
    {
        using var response = await http.PostAsJsonAsync($"/api/accounts/{route}", new { email, password });
        Assert.Equal(status, response.StatusCode);
    }

    private sealed record AccountView(string Id, string Email);
}
