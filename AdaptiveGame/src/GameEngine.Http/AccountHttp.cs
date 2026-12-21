using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameEngine.Http;

public static class AccountHttp
{
    public static async Task<WebApplication> BuildAsync(string[] args)
    {
        if (args.Contains("--server") || args.Contains("--file"))
        {
            throw new ArgumentException("Account mode runs separately from matches and the game demo.");
        }

        var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--accounts").ToArray());
        MatchHttp.ConfigureLocalBinding(builder);
        var databasePath = builder.Configuration["Accounts:DatabasePath"];
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Account mode requires --Accounts:DatabasePath <path>.");
        }

        var connectionString = new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(databasePath) }.ToString();
        builder.Services.AddDbContext<AccountDatabase>(options => options.UseSqlite(connectionString));
        builder.Services.AddIdentityCore<IdentityUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 15;
            })
            .AddEntityFrameworkStores<AccountDatabase>()
            .AddSignInManager();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        builder.Services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "adaptive.accounts";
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
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        var accounts = app.MapGroup("/api/accounts");
        accounts.MapPost("/register", Register);
        accounts.MapPost("/login", Login);
        accounts.MapGet("/me", CurrentAccount).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> Register(Credentials request, UserManager<IdentityUser> users)
    {
        if (!new EmailAddressAttribute().IsValid(request.Email) ||
            string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return Results.BadRequest();
        }

        try
        {
            var user = new IdentityUser { UserName = request.Email, Email = request.Email };
            var result = await users.CreateAsync(user, request.Password);
            return result.Succeeded ? Results.Created("/api/accounts/me", null) : Results.BadRequest();
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            // A concurrent registration can take the unique username after Identity validates it.
            return Results.BadRequest();
        }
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

    private static async Task<IResult> CurrentAccount(HttpContext context, UserManager<IdentityUser> users)
    {
        context.Response.Headers.CacheControl = "no-store";
        var account = await users.GetUserAsync(context.User);
        return account is null ? Results.Unauthorized() : Results.Ok(new { account.Id, account.Email });
    }

    private sealed record Credentials(string? Email, string? Password);

    private sealed class AccountDatabase(DbContextOptions<AccountDatabase> options)
        : IdentityDbContext<IdentityUser>(options);
}
