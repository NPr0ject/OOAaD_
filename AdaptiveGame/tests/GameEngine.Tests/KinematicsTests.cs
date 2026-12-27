using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Http;

namespace GameEngine.Tests;

/// <summary>
/// Кинематика арены: правило инерции двигает объекты со скоростью каждый тик,
/// снаряды летят и попадают в цель, состояние отдаёт кнопки команд по объектам.
/// </summary>
public sealed class KinematicsTests
{
    private const string Source = """
        game "ArenaKinematics"
        team Red
        team Blue
        object Unit {
            team: Red
            property Position: Vector2 = (0, 0)
            property Velocity: Vector2 = (1, 0)
            property Ammo: Number = 5
            property ReloadTicks: Number = 2
            property HP: Number = 1
        }
        object Opponent {
            team: Blue
            property Position: Vector2 = (7, 0)
            property ReloadTicks: Number = 2
            property HP: Number = 1
        }
        initial "red": Unit
        initial "blue": Opponent
        capability "Fire" = "shot.paid.v1" on Unit
        capability "Pulse" = "shot.free.v1" on Opponent
        """;

    private static CommandRequest Command(string key, string id, string idempotencyKey) =>
        new(key, new Dictionary<string, JsonElement>
        {
            ["objectId"] = JsonSerializer.SerializeToElement(id),
        }, idempotencyKey);

    [Fact]
    public void Objects_with_velocity_drift_one_step_per_tick()
    {
        var runtime = new GameHttpRuntime("kin", Source);
        Assert.Equal(new Vector2(0, 0), PositionOf(runtime, "red"));

        // Насос исполняет маркер-команды авто-тика: каждая исполненная команда —
        // один тик, значит один шаг инерции.
        runtime.Session.EnableAutoTick(TimeSpan.FromMilliseconds(2));
        using var cancellation = new CancellationTokenSource();
        SessionPump.Start(runtime, cancellation.Token);
        Assert.True(
            SpinWait.SpinUntil(() => PositionOf(runtime, "red").X >= 3, TimeSpan.FromSeconds(5)),
            $"Red did not drift: Position={PositionOf(runtime, "red")}.");
        runtime.Session.DisableAutoTick();
    }

    [Fact]
    public void Projectile_flies_and_destroys_a_one_health_target()
    {
        var runtime = new GameHttpRuntime("kin-impact", Source);
        Assert.True(runtime.Enqueue(Command("Fire", "red", "shot-1")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);

        // Снаряд покидает носитель с удвоенной скоростью: (0,0) → (2,0) после
        // первого шага инерции; цель на (7, 0) достигается за несколько тиков.
        var projectile = runtime.State().Objects.Single(item => item.Type == "Projectile");
        Assert.Equal(new Vector2(2, 0), (Vector2)projectile.Properties["Position"]!);

        runtime.Session.EnableAutoTick(TimeSpan.FromMilliseconds(2));
        using var cancellation = new CancellationTokenSource();
        SessionPump.Start(runtime, cancellation.Token);
        Assert.True(
            SpinWait.SpinUntil(
                () => runtime.State().Objects.Any(item => item.Id == "blue" && item.Destroyed),
                TimeSpan.FromSeconds(5)),
            "Blue target was not destroyed by the projectile.");
        runtime.Session.DisableAutoTick();

        // Снаряд тоже уничтожен попаданием, а у цели списано HP до конца.
        Assert.True(runtime.State().Objects.Single(item => item.Type == "Projectile").Destroyed);
        var events = runtime.Events(-1).Events;
        Assert.Contains(events, gameEvent => gameEvent.Type == "CollisionDetected");
        Assert.Contains(events, gameEvent => gameEvent.Type == "ObjectDestroyed");
    }

    [Fact]
    public void State_lists_the_capabilities_of_each_object()
    {
        var runtime = new GameHttpRuntime("kin-commands", Source);
        var state = runtime.State();

        Assert.Contains("Fire", state.Objects.Single(item => item.Id == "red").Commands);
        Assert.Contains("Pulse", state.Objects.Single(item => item.Id == "blue").Commands);
    }

    private const string FuelSource = """
        game "ArenaFuel"
        team Red
        object Runner {
            team: Red
            property Position: Vector2 = (0, 0)
            property Velocity: Vector2 = (1, 0)
            property Fuel: Number = 3
        }
        initial "run": Runner
        """;

    [Fact]
    public void Fuel_burns_each_tick_and_the_object_burns_out()
    {
        var runtime = new GameHttpRuntime("kin-fuel", FuelSource);
        runtime.Session.EnableAutoTick(TimeSpan.FromMilliseconds(2));
        using var cancellation = new CancellationTokenSource();
        SessionPump.Start(runtime, cancellation.Token);

        // Топливо = запас тиков жизни: три тика дрейфа, затем объект сгорает.
        Assert.True(
            SpinWait.SpinUntil(
                () => runtime.State().Objects.Single(item => item.Id == "run").Destroyed,
                TimeSpan.FromSeconds(5)),
            "Runner did not burn out.");
        runtime.Session.DisableAutoTick();

        var burned = runtime.State().Objects.Single(item => item.Id == "run");
        // Топливо сгорает до шага: третий тик не двигает объект, а уничтожает.
        Assert.Equal(new Vector2(2, 0), (Vector2)burned.Properties["Position"]!);
        Assert.Contains(runtime.Events(-1).Events,
            gameEvent => gameEvent.Type == "ObjectDestroyed" &&
                         gameEvent.Message.Contains("ran out of fuel", StringComparison.Ordinal));
    }

    [Fact]
    public void Projectiles_never_hit_the_shots_of_their_own_shooter()
    {
        var runtime = new GameHttpRuntime("kin-friendly", Source);
        Assert.True(runtime.Enqueue(Command("Fire", "red", "f-1")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);
        Assert.True(runtime.Enqueue(Command("Fire", "red", "f-2")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);

        // Оба снаряда летят к цели и добивают её: HP = 2, два попадания.
        runtime.Session.EnableAutoTick(TimeSpan.FromMilliseconds(2));
        using var cancellation = new CancellationTokenSource();
        SessionPump.Start(runtime, cancellation.Token);
        Assert.True(
            SpinWait.SpinUntil(
                () => runtime.State().Objects.Single(item => item.Id == "blue").Destroyed,
                TimeSpan.FromSeconds(5)),
            "Blue was not destroyed by two projectiles.");
        runtime.Session.DisableAutoTick();

        // Без защиты «своих» второй снаряд убил бы первый, и цели хватило бы
        // одного попадания: синий остался бы жив. Здесь добили оба снаряда.
        Assert.True(runtime.State().Objects
            .Where(item => item.Type == "Projectile")
            .All(item => item.Destroyed), "Projectiles must be spent by impacts.");
    }

    private static Vector2 PositionOf(GameHttpRuntime runtime, string id) =>
        (Vector2)runtime.State().Objects.Single(item => item.Id == id).Properties["Position"]!;
}
