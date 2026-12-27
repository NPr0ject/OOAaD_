using GameEngine.IoC;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Singleton — антипаттерн; но гарантию одной ссылки даёт регистрация
/// в IoC»: вместо статического поля-синглтона зависимость регистрируется в IoC
/// как фабрика, возвращающая общий экземпляр. Любой Resolve — с любого потока
/// и из любого scope — выдаёт одну и ту же ссылку.
/// </summary>
public sealed class IocSingletonPatternTests
{
    /// <summary>
    /// Обычный сервис без статического состояния: единственность экземпляра
    /// обеспечивает не сам класс, а регистрация фабрики в IoC.
    /// </summary>
    private sealed class SingletonService
    {
        public int Constructed => _constructed;

        private int _constructed;

        public SingletonService() => Interlocked.Increment(ref _constructed);
    }

    [Fact]
    public async Task Shared_instance_registration_returns_same_reference_from_any_thread()
    {
        GameScopes.CurrentSet(GameScopes.Root);
        var key = $"Tests.Singleton.{Guid.NewGuid():N}";
        var shared = new SingletonService();

        // Фабрика игнорирует аргументы и всегда отдаёт один и тот же объект:
        // гарантия «ровно одна ссылка» живёт в регистрации, а не в классе.
        GameIoC.Register(key, _ => shared);

        var onTestThread = GameIoC.Resolve<SingletonService>(key);
        var onWorkerThread = await Task.Run(() => GameIoC.Resolve<SingletonService>(key));

        Assert.Same(shared, onTestThread);
        Assert.Same(shared, onWorkerThread);

        // Параллельные Resolve с разных потоков — все получают одну ссылку.
        var resolutions = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => GameIoC.Resolve<SingletonService>(key)))
            .ToArray();

        Assert.All(
            await Task.WhenAll(resolutions),
            resolved => Assert.Same(shared, resolved));
    }

    [Fact]
    public async Task Lazy_factory_constructs_exactly_one_instance_despite_parallel_resolves()
    {
        GameScopes.CurrentSet(GameScopes.Root);
        var key = $"Tests.Singleton.Lazy.{Guid.NewGuid():N}";
        var lazy = new Lazy<SingletonService>(() => new SingletonService(),
            LazyThreadSafetyMode.ExecutionAndPublication);

        // Фабрика может вызываться при каждом Resolve — единственность
        // экземпляра обеспечивает Lazy поверх регистрации в IoC.
        GameIoC.Register(key, _ => lazy.Value);

        var resolutions = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => GameIoC.Resolve<SingletonService>(key)))
            .ToArray();

        var all = await Task.WhenAll(resolutions);

        Assert.All(all, resolved => Assert.Same(lazy.Value, resolved));
        Assert.Equal(1, all[0].Constructed);
    }
}
