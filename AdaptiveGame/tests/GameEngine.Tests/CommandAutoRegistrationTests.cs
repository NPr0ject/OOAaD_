using GameEngine.Abstractions;
using GameEngine.Hosting;
using GameEngine.IoC;
using Xunit;

namespace GameEngine.Tests;

/// <summary>Интерфейсный контракт для проверки авто-регистрации.</summary>
public interface ITestSpinTarget
{
    int Angle { get; set; }
}

/// <summary>Подходящая команда: один публичный конструктор с одним интерфейсным параметром.</summary>
public sealed class TestSpinCommand : ICommand
{
    private readonly ITestSpinTarget _target;

    public TestSpinCommand(ITestSpinTarget target) => _target = target;

    public void Execute() => _target.Angle += 1;
}

/// <summary>Неподходящая команда: единственный конструктор имеет два параметра.</summary>
public sealed class TestTwoParameterSpinCommand : ICommand
{
    public TestTwoParameterSpinCommand(ITestSpinTarget target, string name)
    {
    }

    public void Execute()
    {
    }
}

/// <summary>Неподходящая команда: параметр конструктора — класс, а не интерфейс.</summary>
public sealed class TestClassParameterSpinCommand : ICommand
{
    public TestClassParameterSpinCommand(TestSpinDependency dependency)
    {
    }

    public void Execute()
    {
    }
}

/// <summary>Классовый тип зависимости: заведомо не интерфейс.</summary>
public sealed class TestSpinDependency
{
}

/// <summary>
/// Не регистрируется: имя не оканчивается на «Command», хотя остальным критериям
/// удовлетворяет.
/// </summary>
public sealed class TestSpinHandler : ICommand
{
    public TestSpinHandler(ITestSpinTarget target)
    {
    }

    public void Execute()
    {
    }
}

/// <summary>
/// Тесты авто-регистрации команд и адаптеров по сканированию сборки. Регистрации
/// в root scope живут на весь процесс, а ключи выводятся из имён типов, поэтому
/// <see cref="CommandRegistration.RegisterFrom(Assembly)"/> вызывается один раз
/// через lazy static.
/// </summary>
public sealed class CommandAutoRegistrationTests
{
    private static readonly Lazy<IReadOnlyList<string>> Registered = new(() =>
        CommandRegistration.RegisterFrom(typeof(CommandAutoRegistrationTests).Assembly));

    private static string CommandKey =>
        "Commands_" + typeof(TestSpinCommand).FullName!.Replace('.', '_');

    private static string AdapterKey =>
        typeof(ITestSpinTarget).FullName!.Replace('.', '_') + "Adapter";

    private static GameItem NewTarget() => new(
        "target-1",
        "target",
        new Dictionary<string, object?> { ["Angle"] = 5 });

    [Fact]
    public void Command_is_registered_and_executes_through_adapter_proxy()
    {
        var keys = Registered.Value;
        Assert.Contains(CommandKey, keys);

        var item = NewTarget();
        var command = Assert.IsType<TestSpinCommand>(
            GameIoC.Resolve<ICommand>(CommandKey, item));

        command.Execute();

        // Действие выполнено через прокси: запись ушла в property bag объекта.
        Assert.Equal(6, item["Angle"]);
    }

    [Fact]
    public void Adapter_is_registered_under_interface_key()
    {
        _ = Registered.Value;

        var adapter = GameIoC.Resolve(AdapterKey, NewTarget());

        Assert.IsAssignableFrom<ITestSpinTarget>(adapter);
        Assert.IsNotType<TestSpinCommand>(adapter);
    }

    [Fact]
    public void Adapter_read_and_write_roundtrip_through_proxy()
    {
        _ = Registered.Value;
        var item = NewTarget();

        var adapter = (ITestSpinTarget)GameIoC.Resolve(AdapterKey, item);
        Assert.Equal(5, adapter.Angle);

        adapter.Angle = 41;
        Assert.Equal(41, item["Angle"]);
    }

    [Fact]
    public void Unsuitable_classes_are_not_registered()
    {
        _ = Registered.Value;

        var twoParameters = "Commands_" +
            typeof(TestTwoParameterSpinCommand).FullName!.Replace('.', '_');
        var classParameter = "Commands_" +
            typeof(TestClassParameterSpinCommand).FullName!.Replace('.', '_');
        var wrongSuffix = "Commands_" +
            typeof(TestSpinHandler).FullName!.Replace('.', '_');

        Assert.Throws<InvalidOperationException>(() => GameIoC.Resolve<ICommand>(twoParameters));
        Assert.Throws<InvalidOperationException>(() => GameIoC.Resolve<ICommand>(classParameter));
        Assert.Throws<InvalidOperationException>(() => GameIoC.Resolve<ICommand>(wrongSuffix));
    }

    [Fact]
    public void Repeated_registration_of_same_assembly_is_skipped_safely()
    {
        var first = Registered.Value;
        var second = CommandRegistration.RegisterFrom(typeof(CommandAutoRegistrationTests).Assembly);

        // Повторный вызов не бросает и не перерегистрирует: сборка уже обработана.
        Assert.Empty(second);
        Assert.Equal(first.Count, Registered.Value.Count);

        // Зарегистрированное ранее продолжает разрешаться.
        Assert.NotNull(GameIoC.Resolve<ICommand>(CommandKey, NewTarget()));
    }
}
