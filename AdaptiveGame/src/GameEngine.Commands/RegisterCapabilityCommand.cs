using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class RegisterCapabilityCommand : ICommand
{
    private readonly IScope _scope;
    private readonly string _key;
    private readonly Func<object[], object> _factory;

    public RegisterCapabilityCommand(IScope scope, string key, Func<object[], object> factory)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _key = key;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public void Execute() => _scope.Register(_key, _factory);
}
