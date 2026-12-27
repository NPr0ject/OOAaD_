using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GameEngine.Http;
using GameEngine.Server;
using Microsoft.Data.Sqlite;

namespace GameEngine.Tests;

public sealed class AccountEndpointTests
{
    private sealed class QueueClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
        public void Advance(int seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }

    private sealed class TwoRatings : IPlayerRatingReader
    {
        private readonly Dictionary<string, int> _ratings = new();
        public int? GetRating(string accountId)
        {
            _ratings.TryAdd(accountId, _ratings.Count == 0 ? 1000 : 1150);
            return _ratings[accountId];
        }
    }

    [Fact]
    public async Task Polling_pairs_waiting_accounts_only_when_both_rating_windows_allow_it()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-rating-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        var clock = new QueueClock();
        const string queue = "/api/matchmaking/queue/me";
        const string invite = queue + "/invitation";
        const string password = "Strong-Test-42!";
        try
        {
            await using var app = await AccountHttp.BuildAsync(["--accounts", "--server",
                "--file", Path.Combine(AppContext.BaseDirectory, "games", "movement-heading.game"),
                "--Accounts:DatabasePath", databasePath, "--urls", "http://127.0.0.1:0"],
                matchmaking: new MatchmakingOptions(new TwoRatings(), Clock: clock));
            await app.StartAsync();
            var root = new Uri(Assert.Single(app.Urls));
            using var first = new HttpClient { BaseAddress = root };
            using var second = new HttpClient { BaseAddress = root };
            foreach (var (client, email) in new[] { (first, "a@example.test"), (second, "b@example.test") })
            {
                await ExpectPost(client, "register", email, password, HttpStatusCode.Created);
                await ExpectPost(client, "login", email, password, HttpStatusCode.NoContent);
                clock.Advance(30);
                using var joined = await client.PutAsync(queue + "?rating=1000", null);
                Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
            }
            clock.Advance(29);
            using var waiting = await first.GetAsync(invite);
            Assert.Equal(HttpStatusCode.NotFound, waiting.StatusCode);
            clock.Advance(1);
            var lobby = Assert.IsType<LobbyInvitation>(await second.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(lobby, await first.GetFromJsonAsync<LobbyInvitation>(invite));
            await app.StopAsync();
        }
        finally
        {
            RemoveDatabase(directory, databasePath);
        }
    }

    [Fact]
    public async Task Server_modes_isolate_players_and_start_the_exact_selected_profile()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-modes-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        var games = Path.Combine(AppContext.BaseDirectory, "games");
        const string queue = "/api/matchmaking/queue/me";
        const string modes = "/api/matchmaking/modes";
        const string invite = queue + "/invitation";
        const string tracks = queue + "?mode=movement-tracks";
        const string password = "Strong-Test-42!";
        try
        {
            await using var app = await AccountHttp.BuildAsync(["--accounts", "--server",
                "--file", Path.Combine(games, "movement-heading.game"),
                "--file", Path.Combine(games, "movement-tracks.game"),
                "--Accounts:DatabasePath", databasePath, "--urls", "http://127.0.0.1:0"]);
            await app.StartAsync();
            var root = new Uri(Assert.Single(app.Urls));
            using var first = new HttpClient { BaseAddress = root };
            using var second = new HttpClient { BaseAddress = root };
            Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(modes)).StatusCode);
            foreach (var (client, email) in new[] { (first, "a@example.test"), (second, "b@example.test") })
            {
                await ExpectPost(client, "register", email, password, HttpStatusCode.Created);
                await ExpectPost(client, "login", email, password, HttpStatusCode.NoContent);
            }
            var catalog = await first.GetFromJsonAsync<JsonElement>(modes);
            Assert.Equal("movement-heading", catalog.GetProperty("defaultMode").GetString());
            var profiles = catalog.GetProperty("modes").EnumerateArray().ToDictionary(
                item => item.GetProperty("name").GetString()!, item => item.GetProperty("profile").GetString());
            Assert.Equal("heading", profiles["movement-heading"]);
            Assert.Equal("tracks", profiles["movement-tracks"]);
            Assert.Equal(HttpStatusCode.BadRequest, (await first.PutAsync(queue + "?mode=missing", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await first.PutAsync(queue, null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await second.PutAsync(tracks + "&rulesHash=ignored", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync(invite)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync(invite)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await first.PutAsync(tracks, null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(queue)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await first.PutAsync(tracks, null)).StatusCode);
            var lobby = Assert.IsType<LobbyInvitation>(await first.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal("movement-tracks", lobby.Mode);
            Assert.Equal(HttpStatusCode.Conflict, (await second.PutAsync(queue, null)).StatusCode);
            Assert.Equal(lobby, await second.GetFromJsonAsync<LobbyInvitation>(invite));
            var accept = $"{invite}/{lobby.LobbyId}";
            Assert.Equal(HttpStatusCode.OK, (await first.PutAsync(accept, null)).StatusCode);
            using var confirmation = await second.PutAsync(accept, null);
            var ready = Assert.IsType<LobbyInvitation>(await confirmation.Content.ReadFromJsonAsync<LobbyInvitation>());
            Assert.Equal(lobby.Mode, ready.Mode);
            Assert.True(ready.Ready);
            var commands = $"/api/matches/{ready.MatchId}/commands";
            using var post = await first.PostAsJsonAsync(commands, new MatchCommand("Movement", "red", "one"));
            Assert.Equal(HttpStatusCode.Accepted, post.StatusCode);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            MatchOutcome? result;
            do
            {
                await Task.Delay(10, timeout.Token);
                result = await second.GetFromJsonAsync<MatchOutcome>(commands + "/1", timeout.Token);
                Assert.NotNull(result);
            } while (result.Status == "Accepted");
            Assert.Equal("Applied", result.Status);
            var position = Assert.IsType<JsonElement>(result.Properties!["Position"]);
            Assert.Equal(6, position.GetProperty("x").GetDouble());
            Assert.Equal(0, position.GetProperty("y").GetDouble());
            await app.StopAsync();
        }
        finally
        {
            RemoveDatabase(directory, databasePath);
        }
    }

    [Fact]
    public async Task Combined_host_keeps_loopback_and_requires_a_confirmed_session_for_matches()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-combined-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        var profile = Path.Combine(AppContext.BaseDirectory, "games", "movement-heading.game");
        string[] args = ["--server", "--accounts", "--file", profile, "--Accounts:DatabasePath", databasePath];
        const string email = "player@example.test";
        const string password = "Strong-Test-42!";
        const string match = "/api/matches/movement-heading";
        var move = new MatchCommand("Movement", "red", "first");
        var mail = new CapturedMail();
        try
        {
            Assert.Throws<ArgumentException>(() => MatchHttp.Build(args));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                AccountHttp.BuildAsync([.. args, "--urls", "http://0.0.0.0:0"], mail));
            Assert.False(File.Exists(databasePath));
            await using var app = await AccountHttp.BuildAsync([.. args, "--urls", "http://127.0.0.1:0"], mail);
            await app.StartAsync();
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { BaseAddress = new Uri(Assert.Single(app.Urls)) };
            await ExpectPost(http, "register", email, password, HttpStatusCode.Created);
            await ExpectPost(http, "login", email, password, HttpStatusCode.Unauthorized);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync(match + "/commands", move)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(match + "/commands/1")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync(match + "/restart", null)).StatusCode);

            var message = Assert.Single(mail.Messages);
            await ExpectConfirmation(http, message.AccountId, message.Token, HttpStatusCode.NoContent);
            await ExpectPost(http, "login", email, password, HttpStatusCode.NoContent);
            Assert.Equal(new AccountView(message.AccountId, email), await http.GetFromJsonAsync<AccountView>("/api/accounts/me"));
            using var post = await http.PostAsJsonAsync(match + "/commands", move);
            Assert.Equal(HttpStatusCode.Accepted, post.StatusCode);
            Assert.Equal(match + "/commands/1", post.Headers.Location!.OriginalString);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            MatchOutcome? result;
            do
            {
                await Task.Delay(10, timeout.Token);
                result = await http.GetFromJsonAsync<MatchOutcome>(post.Headers.Location, timeout.Token);
                Assert.NotNull(result);
            } while (result.Status == "Accepted");
            Assert.Equal("Applied", result.Status);
            Assert.Equal(1, result.Tick);
            Assert.Contains("ObjectMoved", result.Events);
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync(match + "/restart", null)).StatusCode);
            await app.StopAsync();
        }
        finally
        {
            RemoveDatabase(directory, databasePath);
        }
    }

    [Fact]
    public async Task Queue_uses_the_logged_in_account_and_repeated_join_keeps_order()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-queue-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        var profile = Path.Combine(AppContext.BaseDirectory, "games", "movement-free.game");
        const string queue = "/api/matchmaking/queue/me";
        const string password = "Strong-Test-42!";
        try
        {
            await using var app = await AccountHttp.BuildAsync(["--accounts", "--server", "--file", profile,
                "--Accounts:DatabasePath", databasePath, "--urls", "http://127.0.0.1:0"]);
            await app.StartAsync();
            var root = new Uri(Assert.Single(app.Urls));
            using var first = new HttpClient { BaseAddress = root };
            using var second = new HttpClient { BaseAddress = root };
            const string invite = queue + "/invitation";
            using var outsider = new HttpClient { BaseAddress = root };
            Assert.Equal(HttpStatusCode.Unauthorized, (await outsider.GetAsync(invite)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await first.PutAsync(queue, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await first.DeleteAsync(queue)).StatusCode);
            foreach (var (http, email) in new[] { (first, "one@example.test"), (second, "two@example.test") })
            {
                await ExpectPost(http, "register", email, password, HttpStatusCode.Created);
                await ExpectPost(http, "login", email, password, HttpStatusCode.NoContent);
            }

            static async Task<long> Join(HttpClient client)
            {
                using var response = await client.PutAsync(queue + "?accountId=ignored", null);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<QueueReceipt>())!.Ticket;
            }

            Assert.All(await Task.WhenAll(Join(first), Join(first)), id => Assert.Equal(1L, id));
            Assert.Equal(2L, await Join(second));
            var old = Assert.IsType<LobbyInvitation>(await first.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(queue)).StatusCode);
            Assert.Equal(2L, await Join(second));
            Assert.Equal(3L, await Join(first));
            var current = Assert.IsType<LobbyInvitation>(await second.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.NotEqual(old.LobbyId, current.LobbyId);
            Assert.Equal(current, await first.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(HttpStatusCode.NotFound, (await first.PutAsync($"{invite}/{old.LobbyId}", null)).StatusCode);
            var accept = $"{invite}/{current.LobbyId}";
            Assert.Equal(HttpStatusCode.Unauthorized, (await outsider.PutAsync(accept, null)).StatusCode);
            await ExpectPost(outsider, "register", "third@example.test", password, HttpStatusCode.Created);
            await ExpectPost(outsider, "login", "third@example.test", password, HttpStatusCode.NoContent);
            var owner = await first.GetFromJsonAsync<AccountView>("/api/accounts/me");
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{invite}?accountId={owner!.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsync($"{accept}?accountId={owner.Id}", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await first.PutAsync(accept, null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await first.PutAsync(accept, null)).StatusCode);
            Assert.Equal("movement-free", current.Mode);
            Assert.Equal(current with { Accepted = true }, await first.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(current, await second.GetFromJsonAsync<LobbyInvitation>(invite));
            var responses = await Task.WhenAll(second.PutAsync(accept, null), second.PutAsync(accept, null));
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var ready = Assert.IsType<LobbyInvitation>(await responses[0].Content.ReadFromJsonAsync<LobbyInvitation>());
            Assert.True(ready.Ready && ready.Accepted);
            Assert.False(string.IsNullOrWhiteSpace(ready.MatchId));
            Assert.Equal(ready, await responses[1].Content.ReadFromJsonAsync<LobbyInvitation>());
            Assert.Equal(ready, await first.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(ready, await second.GetFromJsonAsync<LobbyInvitation>(invite));
            Assert.Equal(HttpStatusCode.OK, (await second.PutAsync(accept, null)).StatusCode);
            Assert.Equal(ready, await second.GetFromJsonAsync<LobbyInvitation>(invite));
            var match = $"/api/matches/{ready.MatchId}";
            // После выхода первого игрока второму досталась первая команда (Red).
            var move = new MatchCommand("Movement", "blue", "first");
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync(match + "/commands", move)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync(match + "/restart", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await second.PostAsJsonAsync(match + "/commands", move)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync(match + "/commands/1")).StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, (await first.PostAsJsonAsync(match + "/commands", move)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(match + "/commands/1")).StatusCode);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            MatchOutcome? outcome;
            do
            {
                await Task.Delay(10, timeout.Token);
                outcome = await second.GetFromJsonAsync<MatchOutcome>(match + "/commands/1", timeout.Token);
                Assert.NotNull(outcome);
            } while (outcome.Status == "Accepted");
            Assert.Equal("Applied", outcome.Status);
            Assert.Equal(1, outcome.Tick);
            Assert.Equal(HttpStatusCode.NoContent, (await second.PostAsync(match + "/restart", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(match + "/commands/1")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync("/api/matches/movement-free/commands/1")).StatusCode);
            var red = new MatchCommand("Movement", "red", "second");
            Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(match + "/commands", red)).StatusCode);
            using var accepted = await second.PostAsJsonAsync(match + "/commands", red);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            Assert.Equal(2L, (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sequence").GetInt64());
            await app.StopAsync();
        }
        finally
        {
            RemoveDatabase(directory, databasePath);
        }
    }

    private sealed record QueueReceipt(long Ticket);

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
                using var confirmation = await http.PostAsJsonAsync("/api/accounts/confirm-email", new { });
                Assert.Equal(HttpStatusCode.NotFound, confirmation.StatusCode);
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
            RemoveDatabase(directory, databasePath);
        }
    }

    [Fact]
    public async Task Confirmation_mail_unlocks_sign_in_only_for_its_account()
    {
        var directory = Directory.CreateTempSubdirectory("adaptive-confirmation-");
        var databasePath = Path.Combine(directory.FullName, "accounts.db");
        string[] args = ["--accounts", "--Accounts:DatabasePath", databasePath, "--urls", "http://127.0.0.1:0"];
        const string firstEmail = "first@example.test";
        const string secondEmail = "second@example.test";
        const string password = "Strong-Test-42!";
        var mail = new CapturedMail();
        try
        {
            await using var app = await AccountHttp.BuildAsync(args, mail);
            await app.StartAsync();
            var cookies = new CookieContainer();
            using var http = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false })
                { BaseAddress = new Uri(Assert.Single(app.Urls)) };

            await ExpectPost(http, "register", firstEmail, password, HttpStatusCode.Created);
            await ExpectPost(http, "register", firstEmail, password, HttpStatusCode.BadRequest);
            var first = Assert.Single(mail.Messages);
            Assert.Equal(firstEmail, first.Email);
            await ExpectPost(http, "login", firstEmail, password, HttpStatusCode.Unauthorized);
            Assert.Empty(cookies.GetCookies(http.BaseAddress));

            await ExpectPost(http, "register", secondEmail, password, HttpStatusCode.Created);
            var second = Assert.Single(mail.Messages, message => message.Email == secondEmail);
            await ExpectConfirmation(http, second.AccountId, first.Token, HttpStatusCode.BadRequest);
            await ExpectPost(http, "login", secondEmail, password, HttpStatusCode.Unauthorized);
            await ExpectConfirmation(http, first.AccountId, first.Token, HttpStatusCode.NoContent);
            await ExpectConfirmation(http, first.AccountId, first.Token, HttpStatusCode.BadRequest);
            Assert.Empty(cookies.GetCookies(http.BaseAddress));

            await ExpectPost(http, "login", firstEmail, password, HttpStatusCode.NoContent);
            Assert.Equal(new AccountView(first.AccountId, firstEmail), await http.GetFromJsonAsync<AccountView>("/api/accounts/me"));
            await app.StopAsync();
        }
        finally
        {
            RemoveDatabase(directory, databasePath);
        }
    }

    private static void RemoveDatabase(DirectoryInfo directory, string databasePath)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        SqliteConnection.ClearPool(connection);
        File.Delete(databasePath);
        directory.Delete();
    }

    private static async Task ExpectPost(HttpClient http, string route, string email, string password, HttpStatusCode status)
    {
        using var response = await http.PostAsJsonAsync($"/api/accounts/{route}", new { email, password });
        Assert.Equal(status, response.StatusCode);
    }

    private static async Task ExpectConfirmation(HttpClient http, string accountId, string token, HttpStatusCode status)
    {
        using var response = await http.PostAsJsonAsync("/api/accounts/confirm-email", new { accountId, token });
        Assert.Equal(status, response.StatusCode);
    }

    private sealed record AccountView(string Id, string Email);

    private sealed class CapturedMail : IAccountConfirmationMail
    {
        public ConcurrentQueue<AccountConfirmationMessage> Messages { get; } = new();

        public Task DeliverAsync(AccountConfirmationMessage message, CancellationToken cancellationToken)
        {
            Messages.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
