using System.ComponentModel.DataAnnotations;
using GameEngine.Abstractions;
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
        Require.That(withMatches || !args.Contains("--file"),
            () => new ArgumentException("Account mode requires --server to load matches."));

        var hostArgs = args.Where(arg => arg != "--accounts").ToArray();
        var builder = HostBuilders[withMatches](hostArgs, matchmaking);
        var databasePath = builder.Configuration["Accounts:DatabasePath"];
        Require.That(!string.IsNullOrWhiteSpace(databasePath),
            () => new ArgumentException("Account mode requires --Accounts:DatabasePath <path>."));

        var connectionString = new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(databasePath!) }
            .ToString();
        builder.Services.AddDbContext<AccountDatabase>(options => options.UseSqlite(connectionString));
        var identity = builder.Services.AddIdentityCore<IdentityUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 15;
                options.SignIn.RequireConfirmedEmail = confirmationMail is not null;
            })
            .AddEntityFrameworkStores<AccountDatabase>()
            .AddSignInManager();
        TokenProviders[confirmationMail is not null](identity);

        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        builder.Services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = CookieNames[confirmationMail is not null];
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

            // Явная цепочка промежуточных слоёв: аутентификация и лимит запросов
            // должны выполниться до авторизации, авторизация — до эндпоинтов.
            app.UseApiGuard();
            app.UseRouting();
            app.UseAuthentication();
            var limits = new ThrottleOptions();
            app.UseRequestThrottle(http => http.User?.Identity?.Name,
                new TokenBucketThrottle(limits.Capacity, limits.RefillRate, limits.MaxEntries, limits.EntryTtlSeconds));
            app.UseAuthorization();

            MatchEndpointSets[withMatches](app);
            OperationsHttp.MapOperationsEndpoints(app);
            AdminHttp.MapAdminEndpoints(app, requireAuthorization: true);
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
        ConfirmationEndpoints[confirmationMail is not null](accounts);

        return app;
    }

    private static WebApplicationBuilder CreateLocalBuilder(string[] hostArgs)
    {
        var builder = WebApplication.CreateBuilder(hostArgs);
        MatchHttp.ConfigureLocalBinding(builder);
        return builder;
    }

    private static void MapMatchEndpoints(WebApplication app)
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

    private static Task<IResult> GetInvitation(HttpContext context, UserManager<IdentityUser> users,
        MatchmakingQueue queue)
    {
        context.Response.Headers.CacheControl = "no-store";
        return WithCurrentAccount(context, users, account =>
        {
            return HttpResponses.Found(queue.Invitation(account.Id));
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
            return InvitationStates[current?.LobbyId == lobbyId](current!);
        });
    }

    private static Task<IResult> JoinQueue(HttpContext context, UserManager<IdentityUser> users,
        MatchmakingQueue queue, ModeCatalog catalog, string? mode)
    {
        return WithCurrentAccount(context, users, account => JoinOutcome(queue, catalog, mode, account));
    }

    private static IResult JoinOutcome(MatchmakingQueue queue, ModeCatalog catalog, string? mode, IdentityUser account)
    {
        var selected = catalog.Modes.SingleOrDefault(m => m.Name == (mode ?? catalog.DefaultMode));
        return JoinModes[selected is null](queue, mode!, account.Id, selected);
    }

    private static IResult JoinSelected(MatchmakingQueue queue, string mode, string accountId, MatchMode selected)
    {
        var ticket = queue.TryJoinMode(accountId, selected.Name, selected.RulesHash);
        return TicketOutcomes[ticket is null](selected, ticket);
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

    private static Task<IResult> Register(Credentials request, UserManager<IdentityUser> users,
        IAccountConfirmationMail? confirmationMail, CancellationToken cancellationToken) =>
        Registrations[new EmailAddressAttribute().IsValid(request.Email) &&
                      !string.IsNullOrWhiteSpace(request.Email) && !string.IsNullOrEmpty(request.Password)](
            request, users, confirmationMail, cancellationToken);

    /// <summary>Регистрация: неверная форма запроса — 400 без обращения к БД.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Credentials, UserManager<IdentityUser>,
        IAccountConfirmationMail?, CancellationToken, Task<IResult>>> Registrations =
        new Dictionary<bool, Func<Credentials, UserManager<IdentityUser>,
            IAccountConfirmationMail?, CancellationToken, Task<IResult>>>
        {
            [false] = (_, _, _, _) => Task.FromResult<IResult>(Results.BadRequest()),
            [true] = CreateAccount,
        };

    private static async Task<IResult> CreateAccount(Credentials request, UserManager<IdentityUser> users,
        IAccountConfirmationMail? confirmationMail, CancellationToken cancellationToken)
    {
        var user = new IdentityUser { UserName = request.Email, Email = request.Email };
        try
        {
            var result = await users.CreateAsync(user, request.Password!);
            return await RegistrationResults[result.Succeeded](users, user, request, confirmationMail, cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            // A concurrent registration can take the unique username after Identity validates it.
            return Results.BadRequest();
        }
    }

    private static async Task<IResult> DeliverConfirmation(UserManager<IdentityUser> users, IdentityUser user,
        Credentials request, IAccountConfirmationMail confirmationMail, CancellationToken cancellationToken)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        await confirmationMail.DeliverAsync(
            new AccountConfirmationMessage(request.Email!, user.Id, token), cancellationToken);
        return Results.Created("/api/accounts/me", null);
    }

    private static async Task<IResult> ConfirmEmail(Confirmation request, UserManager<IdentityUser> users)
    {
        var invalid = string.IsNullOrWhiteSpace(request.AccountId) || string.IsNullOrWhiteSpace(request.Token);
        var user = await ConfirmationAccounts[invalid](users, request.AccountId!);
        var confirmed = user is not null && await users.IsEmailConfirmedAsync(user);
        var result = await EmailConfirmations[invalid || user is null || confirmed](users, user!, request.Token!);
        return ConfirmResults[result?.Succeeded == true];
    }

    private static async Task<IResult> Login(Credentials request, SignInManager<IdentityUser> signIn)
    {
        var valid = !string.IsNullOrWhiteSpace(request.Email) && !string.IsNullOrEmpty(request.Password);
        return await SignInResults[valid](request, signIn);
    }

    private static async Task<IResult> SignInValid(Credentials request, SignInManager<IdentityUser> signIn)
    {
        var result = await signIn.PasswordSignInAsync(request.Email!, request.Password!,
            isPersistent: false, lockoutOnFailure: true);
        return SignInOutcomes[result.Succeeded];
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
        return await AccountAccesses[account is not null](handle, account!);
    }

    /// <summary>Доступ к аккаунт-эндпоинтам: без аутентифицированного пользователя — 401.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Func<IdentityUser, IResult>, IdentityUser?, Task<IResult>>>
        AccountAccesses = new Dictionary<bool, Func<Func<IdentityUser, IResult>, IdentityUser?, Task<IResult>>>
        {
            [true] = (handle, account) => Task.FromResult(handle(account!)),
            [false] = (_, _) => Task.FromResult<IResult>(Results.Unauthorized()),
        };

    private sealed record Credentials(string? Email, string? Password);

    private sealed record Confirmation(string? AccountId, string? Token);

    private sealed class AccountDatabase(DbContextOptions<AccountDatabase> options)
        : IdentityDbContext<IdentityUser>(options);

    /// <summary>Матчевый сервер собирает builder через MatchHttp; локальный аккаунт-режим
    /// создаёт builder напрямую и сразу настраивает loopback-биндинг.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string[], MatchmakingOptions?, WebApplicationBuilder>>
        HostBuilders = new Dictionary<bool, Func<string[], MatchmakingOptions?, WebApplicationBuilder>>
        {
            [true] = (hostArgs, matchmaking) => MatchHttp.CreateBuilder(hostArgs, matchmaking),
            [false] = (hostArgs, _) => CreateLocalBuilder(hostArgs),
        };

    /// <summary>Токены подтверждения e-mail нужны только при включённой доставке писем.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<IdentityBuilder>> TokenProviders =
        new Dictionary<bool, Action<IdentityBuilder>>
        {
            [true] = identity => identity.AddDefaultTokenProviders(),
            [false] = _ => { },
        };

    /// <summary>Имя cookie: подтверждённый аккаунт-режим использует отдельное имя.</summary>
    private static readonly IReadOnlyDictionary<bool, string> CookieNames = new Dictionary<bool, string>
    {
        [false] = "adaptive.accounts",
        [true] = "adaptive.confirmed-accounts",
    };

    /// <summary>Матчевые конечные точки и очередь ставятся только в режиме --server.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<WebApplication>> MatchEndpointSets =
        new Dictionary<bool, Action<WebApplication>>
        {
            [true] = MapMatchEndpoints,
            [false] = _ => { },
        };

    /// <summary>Конечная точка подтверждения e-mail — только когда письма доставляются.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<RouteGroupBuilder>> ConfirmationEndpoints =
        new Dictionary<bool, Action<RouteGroupBuilder>>
        {
            [true] = accounts => accounts.MapPost("/confirm-email", ConfirmEmail),
            [false] = _ => { },
        };

    /// <summary>Письмо подтверждения отправляется только когда почтовый шлюз задан.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, Credentials,
        IAccountConfirmationMail?, CancellationToken, Task<IResult>>> ConfirmationMails =
        new Dictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, Credentials,
            IAccountConfirmationMail?, CancellationToken, Task<IResult>>>
        {
            [true] = (users, user, request, confirmationMail, cancellationToken) =>
                DeliverConfirmation(users, user, request, confirmationMail!, cancellationToken),
            [false] = (_, _, _, _, _) => Task.FromResult<IResult>(Results.Created("/api/accounts/me", null)),
        };

    /// <summary>Регистрация: неуспешный результат Identity — тот же ответ 400.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, Credentials,
        IAccountConfirmationMail?, CancellationToken, Task<IResult>>> RegistrationResults =
        new Dictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, Credentials,
            IAccountConfirmationMail?, CancellationToken, Task<IResult>>>
        {
            [false] = (_, _, _, _, _) => Task.FromResult<IResult>(Results.BadRequest()),
            [true] = (users, user, request, confirmationMail, cancellationToken) =>
                ConfirmationMails[confirmationMail is not null](
                    users, user, request, confirmationMail, cancellationToken),
        };

    /// <summary>Поиск аккаунта: при неверной форме запроса в БД не обращаемся.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<UserManager<IdentityUser>, string, Task<IdentityUser?>>>
        ConfirmationAccounts = new Dictionary<bool, Func<UserManager<IdentityUser>, string, Task<IdentityUser?>>>
        {
            [false] = (users, accountId) => users.FindByIdAsync(accountId),
            [true] = (_, _) => Task.FromResult<IdentityUser?>(null),
        };

    /// <summary>Подтверждение e-mail: при неверной форме запроса e-mail не подтверждается.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, string,
        Task<IdentityResult?>>> EmailConfirmations =
        new Dictionary<bool, Func<UserManager<IdentityUser>, IdentityUser, string, Task<IdentityResult?>>>
        {
            [false] = async (users, user, token) => await users.ConfirmEmailAsync(user, token),
            [true] = (_, _, _) => Task.FromResult<IdentityResult?>(null),
        };

    /// <summary>Итог подтверждения e-mail.</summary>
    private static readonly IReadOnlyDictionary<bool, IResult> ConfirmResults = new Dictionary<bool, IResult>
    {
        [true] = Results.NoContent(),
        [false] = Results.BadRequest(),
    };

    /// <summary>Вход: неверная форма запроса — 401 без обращения к паролю.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Credentials, SignInManager<IdentityUser>, Task<IResult>>>
        SignInResults = new Dictionary<bool, Func<Credentials, SignInManager<IdentityUser>, Task<IResult>>>
        {
            [false] = (_, _) => Task.FromResult<IResult>(Results.Unauthorized()),
            [true] = SignInValid,
        };

    /// <summary>Итог входа по паролю.</summary>
    private static readonly IReadOnlyDictionary<bool, IResult> SignInOutcomes = new Dictionary<bool, IResult>
    {
        [true] = Results.NoContent(),
        [false] = Results.Unauthorized(),
    };

    /// <summary>Присоединение к очереди: неизвестный режим — 400, без попытки встать в очередь.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchmakingQueue, string, string, MatchMode?, IResult>>
        JoinModes = new Dictionary<bool, Func<MatchmakingQueue, string, string, MatchMode?, IResult>>
        {
            [false] = (queue, mode, accountId, selected) => JoinSelected(queue, mode, accountId, selected!),
            [true] = (_, _, _, _) => Results.BadRequest(new { error = "Unknown mode." }),
        };

    /// <summary>Занятая позиция в очереди — 409, иначе — 200 с билетом.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchMode, long?, IResult>> TicketOutcomes =
        new Dictionary<bool, Func<MatchMode, long?, IResult>>
        {
            [true] = (_, _) => Results.Conflict(new { error = "Leave the queue before changing mode." }),
            [false] = (selected, ticket) => Results.Ok(new { ticket, mode = selected.Name }),
        };

    /// <summary>Приглашение в лобби: актуально — 200, иначе — 404.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<LobbyInvitation, IResult>> InvitationStates =
        new Dictionary<bool, Func<LobbyInvitation, IResult>>
        {
            [true] = current => Results.Ok(current),
            [false] = _ => Results.NotFound(),
        };
}
