using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>Последовательная композиция команд. База для Builder-инициализации и игровых macro.</summary>
public class MacroCommand : ICommand
{
    private readonly IReadOnlyList<ICommand> _commands;

    public MacroCommand(IEnumerable<ICommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _commands = commands.ToArray();
    }

    public MacroCommand(params ICommand[] commands)
        : this((IEnumerable<ICommand>)commands)
    {
    }

    public IReadOnlyList<ICommand> Commands => _commands;

    public void Execute()
    {
        foreach (var step in _commands.Select((command, index) => (Command: command, Index: index)))
        {
            try
            {
                step.Command.Execute();
            }
            catch (CommandRejectedException)
            {
                // Rejection is part of ICommand's observable contract. Wrapping it
                // would turn a normal "action rejected" into an infrastructure failure.
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"Macro command failed at step {step.Index} ({step.Command.GetType().Name}).",
                    exception);
            }
        }
    }
}

/// <summary>Именованная макрокоманда инициализации, собранная Builder-ом.</summary>
public sealed class InitializeGameCommand : MacroCommand
{
    public InitializeGameCommand(IEnumerable<ICommand> commands)
        : base(commands)
    {
    }
}
