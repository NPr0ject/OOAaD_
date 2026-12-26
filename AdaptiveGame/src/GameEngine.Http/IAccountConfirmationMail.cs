namespace GameEngine.Http;

public interface IAccountConfirmationMail
{
    Task DeliverAsync(AccountConfirmationMessage message, CancellationToken cancellationToken);
}

public sealed record AccountConfirmationMessage(string Email, string AccountId, string Token);
