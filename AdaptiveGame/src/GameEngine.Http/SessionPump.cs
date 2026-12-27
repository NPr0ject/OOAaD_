using GameEngine.Abstractions;
using GameEngine.Runtime;

namespace GameEngine.Http;

/// <summary>
/// Фоновый насос тиков single-режима: в серверном режиме очередь качают воркеры,
/// а здесь воркера нет — насос в фоне исполняет <see cref="GameSession.Tick"/>,
/// пока приложение живо и игра в статусе Running. Темп игры задаёт авто-тик
/// (маркер-команды в очереди) либо команды из HTTP; пустой тик — no-op.
/// </summary>
public sealed class SessionPump(GameHttpRuntime game, CancellationToken cancellation)
{
    /// <summary>Пауза насоса между битами, мс: быстрее тикать нет смысла —
    /// визуализация интерполирует и так.</summary>
    private const int BeatMilliseconds = 15;

    /// <summary>Запуск фонового исполнения: возврат мгновенный, задача живёт
    /// до отмены или до остановки игры.</summary>
    public static SessionPump Start(GameHttpRuntime game, CancellationToken cancellation)
    {
        var pump = new SessionPump(game, cancellation);
        _ = Task.Run(pump.Run, CancellationToken.None);
        return pump;
    }

    private async Task Run()
    {
        while (!cancellation.IsCancellationRequested &&
               TerminalStatuses[game.CurrentStatus] is false)
        {
            await PumpBeat();
        }
    }

    private async Task PumpBeat()
    {
        try
        {
            _ = game.CurrentStatus == GameStatus.Running && Flow.Once(() => _ = game.Tick());
        }
        catch (Exception exception)
        {
            // Насос не должен падать из-за одиночного сбоя: игра уйдёт в Failed
            // сама, а ошибки видны в ленте событий и на дашборде.
            Console.Error.WriteLine($"SessionPump: {exception.Message}");
        }

        await Task.Delay(BeatMilliseconds, CancellationToken.None);
    }

    /// <summary>Терминальные статусы: насос останавливается, игра завершена.</summary>
    private static readonly IReadOnlyDictionary<GameStatus, bool> TerminalStatuses =
        new Dictionary<GameStatus, bool>
        {
            [GameStatus.Created] = false,
            [GameStatus.Lobby] = false,
            [GameStatus.Running] = false,
            [GameStatus.Paused] = false,
            [GameStatus.Finished] = true,
            [GameStatus.Failed] = true,
            [GameStatus.Stopped] = true,
        };
}
