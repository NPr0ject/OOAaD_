using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «ExceptionHandler» (последняя страница): стратегия по типу
/// исключения решает — Retry, LogAndDrop или Escalate; выбирается наиболее
/// конкретный тип в иерархии наследования.
/// </summary>
public sealed class ExceptionHandlerTests
{
    private sealed class TransientException : Exception
    {
        public TransientException(string message) : base(message)
        {
        }
    }

    private sealed class PermanentException : Exception
    {
        public PermanentException(string message) : base(message)
        {
        }
    }

    private static readonly ICommand AnyCommand = new FailedCommandView("cmd");

    [Fact]
    public void Retry_strategy_repeats_until_exhausted()
    {
        var handler = new ExceptionHandler()
            .Register<TransientException>(new RetryStrategy(maxAttempts: 3));

        Assert.Equal(ExceptionHandlingAction.Retry, handler.Decide(AnyCommand, new TransientException("x"), 1));
        Assert.Equal(ExceptionHandlingAction.Retry, handler.Decide(AnyCommand, new TransientException("x"), 2));
        Assert.Equal(ExceptionHandlingAction.Escalate, handler.Decide(AnyCommand, new TransientException("x"), 3));
    }

    [Fact]
    public void Most_specific_type_wins()
    {
        var handler = new ExceptionHandler()
            .Register<Exception>(new EscalateStrategy())
            .Register<TransientException>(new RetryStrategy(maxAttempts: 5));

        // TransientException конкретнее Exception — retry.
        Assert.Equal(
            ExceptionHandlingAction.Retry,
            handler.Decide(AnyCommand, new TransientException("x"), 1));

        // PermanentException не зарегистрирован — fallback на Exception.
        Assert.Equal(
            ExceptionHandlingAction.Escalate,
            handler.Decide(AnyCommand, new PermanentException("x"), 1));
    }

    [Fact]
    public void Log_and_drop_reports_failure_without_throwing()
    {
        var handler = new ExceptionHandler()
            .Register<Exception>(new LogAndDropStrategy());

        Assert.Equal(
            ExceptionHandlingAction.LogAndDrop,
            handler.Decide(AnyCommand, new InvalidOperationException("x"), 1));
    }

    [Fact]
    public void Unregistered_exception_escalates_without_handler()
    {
        var handler = new ExceptionHandler();

        Assert.Equal(
            ExceptionHandlingAction.Escalate,
            handler.Decide(AnyCommand, new InvalidOperationException("x"), 1));
    }

    [Fact]
    public void Handler_cap_prevents_infinite_retry()
    {
        var handler = new ExceptionHandler
        {
            MaxAttempts = 4
        }.Register<Exception>(new RetryStrategy(maxAttempts: 1000));

        Assert.Equal(ExceptionHandlingAction.Retry, handler.Decide(AnyCommand, new Exception("x"), 4));
        Assert.Equal(ExceptionHandlingAction.Escalate, handler.Decide(AnyCommand, new Exception("x"), 5));
    }

    /// <summary>
    /// Сессия с обработчиком: транзиентный сбой повторяется, команда в итоге
    /// выполняется, тик растёт. Стабильный сбой — LogAndDrop: игра живёт.
    /// </summary>
    [Fact]
    public void Session_retries_transient_failure_and_finishes_command()
    {
        var events = new InMemoryGameEventSink();
        var adapters = AdapterFactoryBuilder.Create();
        var failingProbe = true;

        var game = new GameBuilder("retry-game", adapters, events)
            .WithTeam("red")
            .WithTeam("blue")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(1, 0))
                .Property("Fuel", 100)
                .Property("MaxFuel", 100)
                .Capability("Movement", (context, item, args) =>
                {
                    if (failingProbe)
                    {
                        failingProbe = false;
                        throw new TransientProbeException("transient probe failure");
                    }

                    return new MoveCommand(context.Adapters, item, context.Events);
                }))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .WithExceptionHandler(new ExceptionHandler()
                .Register<TransientProbeException>(new RetryStrategy(maxAttempts: 3)))
            .BuildAndStart();

        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "r-1");
        var tick = game.Session.Tick();

        Assert.True(tick.CommandExecuted);
        Assert.Null(tick.Error);
        Assert.Equal(1, game.World.Tick);
        Assert.Equal(new Vector2(1, 0), game.World.Find("ship-1")!.Properties["Position"]);
    }

    private sealed class TransientProbeException : Exception
    {
        public TransientProbeException(string message) : base(message)
        {
        }
    }
}
