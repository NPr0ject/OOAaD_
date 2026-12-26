using System.ComponentModel.DataAnnotations;
using GameEngine.Server;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameEngine.Http;

public sealed record MatchmakingOptions(IPlayerRatingReader? Ratings = null,
    IRatingWindowPolicy? Window = null, TimeProvider? Clock = null);

public static class AccountHttp
{
    public static async Task<WebApplication> BuildAsync(string[] args, IAccountConfirmationMail? confirmationMail = null,
        MatchmakingOptions? matchmaking = null)
    {
        var withMatches = args.Contains("--server");
        if (!withMatches && args.Contains("--file"))
        {
            throw new ArgumentException("Account mode requires --server to load matches.");
        }

        var hostArgs = args.Where(arg => arg != "--accounts").ToArray();
        var builder = withMatches ? MatchHttp.CreateBuilder(hostArgs, matchmaking) : WebApplication.CreateBuilder(hostArgs);
        if (!withMatches)
        {
            MatchHttp.ConfigureLocalBinding(builder);
        }
        var databasePath = builder.Configuration["Accounts:DatabasePath"];
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Account mode requires --Accounts:DatabasePath <path>.");
        }

        var connectionString = new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(databasePath) }.ToString();
        builder.Services.AddDbContext<AccountDatabase>(options => options.UseSqlite(connectionString));
        var identity = builder.Services.AddIdentityCore<IdentityUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 15;
                options.SignIn.RequireConfirmedEmail = confirmationMail is not null;
            })
            .AddEntityFrameworkStores<AccountDatabase>()
            .AddSignInManager();
        if (confirmationMail is not null)
        {
            identity.AddDefaultTokenProviders();
        }

        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        builder.Services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = confirmationMail is null ? "adaptive.accounts" : "adaptive.confirmed-accounts";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
        });
        builder.Services.AddAuthorization();

        var app = builder.Build();
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AccountDatabase>().Database.EnsureCreatedAsync();
            if (withMatches)
            {
                MatchHttp.MapMatches(app, requireAccount: true);
                app.MapGet("/api/matchmaking/modes", (ModeCatalog catalog) => Results.Ok(catalog))
                    .RequireAuthorization();
                var queue = app.MapGroup("/api/matchmaking/queue").RequireAuthorization();
                queue.MapPut("/me", JoinQueue);
                queue.MapDelete("/me", LeaveQueue);
                queue.MapGet("/me/invitation", GetInvitation);
                queue.MapPut("/me/invitation/{lobbyId:long}", AcceptInvitation);
            }
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        var accounts = app.MapGroup("/api/accounts");
        accounts.MapPost("/register", (Credentials request, UserManager<IdentityUser> users,
            CancellationToken cancellationToken) => Register(request, users, confirmationMail, cancellationToken));
        accounts.MapPost("/login", Login);
        accounts.MapGet("/me", CurrentAccount).RequireAuthorization();
        if (confirmationMail is not null)
        {
            accounts.MapPost("/confirm-email", ConfirmEmail);
        }

        return app;
    }

    private static Task<IResult> GetInvitation(HttpContext context, UserManager<IdentityUser> users,
        MatchmakingQueue queue)
    {
        context.Response.Headers.CacheControl = "no-store";
        return WithCurrentAccount(context, users, account =>
        {
            return queue.Invitation(account.Id) is { } invitation ? Results.Ok(invitation) : Results.NotFound();
        });
    }

    private static Task<IResult> AcceptInvitation(long lobbyId, HttpContext context,
        UserManager<IdentityUser> users, MatchmakingQueue queue)
    {
        return WithCurrentAccount(context, users, account =>
        {
            try
            {
                queue.Accept(account.Id, lobbyId);
            }
            catch (LobbyStartException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            var current = queue.Invitation(account.Id);
            return current?.LobbyId == lobbyId ? Results.Ok(current) : Results.NotFound();
        });
    }

    private static Task<IResult> JoinQueue(HttpContext context, UserManager<IdentityUser> users,
        MatchmakingQueue queue, ModeCatalog catalog, string? mode)
    {
        return WithCurrentAccount(context, users, account =>
        {
            var selected = catalog.Modes.SingleOrDefault(m => m.Name == (mode ?? catalog.DefaultMode));
            if (selected is null)
            {
                return Results.BadRequest(new { error = "Unknown mode." });
            }
            var ticket = queue.TryJoinMode(account.Id, selected.Name, selected.RulesHash);
            return ticket is null
                ? Results.Conflict(new { error = "Leave the queue before changing mode." })
                : Results.Ok(new { ticket, mode = selected.Name });
        });
    }

    private static Task<IResult> LeaveQueue(HttpContext context, UserManager<IdentityUser> users,
        MatchmakingQueue queue)
    {
        return WithCurrentAccount(context, users, account =>
        {
            queue.Leave(account.Id);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Register(Credentials request, UserManager<IdentityUser> users,
        IAccountConfirmationMail? confirmationMail, CancellationToken cancellationToken)
    {
        if (!new EmailAddressAttribute().IsValid(request.Email) ||
            string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return Results.BadRequest();
        }

        var user = new IdentityUser { UserName = request.Email, Email = request.Email };
        try
        {
            var result = await users.CreateAsync(user, request.Password);
            if (!result.Succeeded)
            {
                return Results.BadRequest();
            }
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            // A concurrent registration can take the unique username after Identity validates it.
            return Results.BadRequest();
        }

        if (confirmationMail is not null)
        {
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            await confirmationMail.DeliverAsync(
                new AccountConfirmationMessage(request.Email, user.Id, token), cancellationToken);
        }

        return Results.Created("/api/accounts/me", null);
    }

    private static async Task<IResult> ConfirmEmail(Confirmation request, UserManager<IdentityUser> users)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId) || string.IsNullOrWhiteSpace(request.Token))
        {
            return Results.BadRequest();
        }

        var user = await users.FindByIdAsync(request.AccountId);
        if (user is null || await users.IsEmailConfirmedAsync(user))
        {
            return Results.BadRequest();
        }

        var result = await users.ConfirmEmailAsync(user, request.Token);
        return result.Succeeded ? Results.NoContent() : Results.BadRequest();
    }

    private static async Task<IResult> Login(Credentials request, SignInManager<IdentityUser> signIn)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return Results.Unauthorized();
        }

        var result = await signIn.PasswordSignInAsync(request.Email, request.Password,
            isPersistent: false, lockoutOnFailure: true);
        return result.Succeeded ? Results.NoContent() : Results.Unauthorized();
    }

    private static Task<IResult> CurrentAccount(HttpContext context, UserManager<IdentityUser> users)
    {
        context.Response.Headers.CacheControl = "no-store";
        return WithCurrentAccount(context, users, account =>
        {
            return Results.Ok(new { account.Id, account.Email });
        });
    }

    private static async Task<IResult> WithCurrentAccount(
        HttpContext context, UserManager<IdentityUser> users, Func<IdentityUser, IResult> handle)
    {
        var account = await users.GetUserAsync(context.User);
        return account is null ? Results.Unauthorized() : handle(account);
    }

    private sealed record Credentials(string? Email, string? Password);

    private sealed record Confirmation(string? AccountId, string? Token);

    private sealed class AccountDatabase(DbContextOptions<AccountDatabase> options)
        : IdentityDbContext<IdentityUser>(options);
}
