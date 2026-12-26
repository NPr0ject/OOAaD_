using System.Reflection;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using Xunit;

namespace GameEngine.Tests;

public sealed class AdapterTests
{
    private sealed class MutableBagItem : IMutableGameItem
    {
        private readonly Dictionary<string, object?> _properties;

        public MutableBagItem(
            string id,
            string type,
            IReadOnlyDictionary<string, object?> properties)
        {
            Id = id;
            Type = type;
            _properties = new Dictionary<string, object?>(
                properties,
                StringComparer.OrdinalIgnoreCase);
        }

        public string Id { get; }

        public string Type { get; }

        public IReadOnlyDictionary<string, object?> Properties => _properties;

        public object? GetProperty(string propertyName) => _properties[propertyName];

        public void SetProperty(string propertyName, object? value) =>
            _properties[propertyName] = value;

        public bool HasProperty(string propertyName) => _properties.ContainsKey(propertyName);
    }

    private sealed class MoveHandler : IAdapterMethodHandler
    {
        public object? Invoke(IGameItem item, MethodInfo method, object?[] args)
        {
            var delta = (Vector2)args[0]!;
            var gameItem = (GameItem)item;
            var position = (Vector2)gameItem["Position"]!;
            gameItem["Position"] = position + delta;
            return null;
        }
    }
    private static DispatchProxyAdapterFactory CreateFactory() =>
        AdapterFactoryBuilder.Create(typeof(AdapterTests).Assembly);

    [Fact]
    public void Auto_strategy_reads_and_writes_property_bag()
    {
        var item = new GameItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?>
            {
                ["Position"] = new Vector2(1, 2),
                ["Velocity"] = new Vector2(3, 4)
            });

        var adapter = CreateFactory().Create<ITestMoving>(item);
        Assert.Equal(new Vector2(1, 2), adapter.Position);
        Assert.Equal(new Vector2(3, 4), adapter.Velocity);

        adapter.Position = new Vector2(5, 6);
        Assert.Equal(new Vector2(5, 6), item["Position"]);
    }

    [Fact]
    public void Custom_strategies_are_separated_by_contract_full_name()
    {
        var item = new GameItem("ship-1", "ship");
        var factory = CreateFactory();

        var ship = factory.Create<ITestShipVelocity>(item);
        var tank = factory.Create<ITestTankVelocity>(item);

        Assert.Equal(new Vector2(1, 2), ship.Velocity);
        Assert.Equal(new Vector2(3, 4), tank.Velocity);
    }

    [Fact]
    public void Derived_contract_uses_base_strategy_when_specific_one_is_missing()
    {
        var item = new GameItem("ship-1", "ship");
        var adapter = CreateFactory().Create<ITestDerivedPosition>(item);

        Assert.Equal(new Vector2(7, 9), adapter.Position);
    }

    [Fact]
    public void More_specific_contract_strategy_overrides_base_strategy()
    {
        var item = new GameItem("ship-1", "ship");
        var factory = CreateFactory();

        var baseAdapter = factory.Create<ITestBasePosition>(item);
        var specificAdapter = factory.Create<ITestSpecificPosition>(item);

        Assert.Equal(new Vector2(7, 9), baseAdapter.Position);
        Assert.Equal(new Vector2(11, 12), specificAdapter.Position);
    }

    [Fact]
    public void Polymorphic_call_through_base_contract_uses_declared_specific_adapter()
    {
        var item = new GameItem("ship-1", "ship");
        ITestBasePosition adapter = CreateFactory().Create<ITestSpecificPosition>(item);

        Assert.Equal(new Vector2(11, 12), adapter.Position);
    }

    [Fact]
    public void Adapter_methods_can_be_delegated_to_registered_handler()
    {
        var factory = CreateFactory();
        factory.RegisterMethodHandler(
            typeof(ITestCommandMoving),
            nameof(ITestCommandMoving.Move),
            new MoveHandler());

        var item = new GameItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?> { ["Position"] = new Vector2(1, 2) });
        var adapter = factory.Create<ITestCommandMoving>(item);

        adapter.Move(new Vector2(2, 3));

        Assert.Equal(new Vector2(3, 5), adapter.Position);
    }

    [Fact]
    public void Auto_strategy_finds_and_writes_inherited_clr_property()
    {
        var item = new DerivedTestItem("ship-1", "ship")
        {
            Position = new Vector2(5, 6)
        };
        item.SetProperty("Position", new Vector2(1, 1));
        var adapter = CreateFactory().Create<ITestClrPosition>(item);

        Assert.Equal(new Vector2(5, 6), adapter.Position);

        adapter.Position = new Vector2(7, 8);

        Assert.Equal(new Vector2(7, 8), item.Position);
        Assert.Equal(new Vector2(1, 1), item["Position"]);
    }

    [Fact]
    public void Auto_strategy_writes_to_custom_mutable_item_without_concrete_GameItem()
    {
        var item = new MutableBagItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?>
            {
                ["Position"] = new Vector2(1, 2),
                ["Velocity"] = new Vector2(3, 4)
            });

        var adapter = CreateFactory().Create<ITestMoving>(item);
        adapter.Position = new Vector2(5, 6);

        Assert.Equal(new Vector2(5, 6), item.Properties["Position"]);
    }

    [Fact]
    public void Read_only_strategy_rejects_write_with_clear_error()
    {
        var item = new GameItem("ship-1", "ship");
        var adapter = CreateFactory().Create<ITestBasePosition>(item);

        var exception = Assert.Throws<NotSupportedException>(
            () => adapter.Position = new Vector2(1, 1));

        Assert.Contains("read-only", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_only_strategy_implementing_only_read_interface_is_supported()
    {
        var item = new GameItem("ship-1", "ship");
        var adapter = CreateFactory().Create<ITestReadOnlyPosition>(item);

        Assert.Equal(new Vector2(21, 22), adapter.Position);

        var exception = Assert.Throws<NotSupportedException>(
            () => adapter.Position = new Vector2(1, 1));

        Assert.Contains("read-only", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            nameof(IReadPropertyStrategy),
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_method_call_through_base_interface_keeps_working_with_cache()
    {
        var factory = CreateFactory();
        factory.RegisterMethodHandler(
            typeof(ITestBaseMovement),
            nameof(ITestBaseMovement.Move),
            new MoveHandler());

        var item = new GameItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?> { ["Position"] = new Vector2(1, 2) });

        var adapter = factory.Create<ITestDerivedMovement>(item);
        ITestBaseMovement baseAdapter = adapter;

        baseAdapter.Move(new Vector2(1, 0));
        adapter.Move(new Vector2(1, 0));
        baseAdapter.Move(new Vector2(1, 0));

        Assert.Equal(new Vector2(4, 2), adapter.Position);
    }

    [Fact]
    public void Repeated_clr_method_call_uses_cached_method_info()
    {
        var item = new AdvancingItem("knight-1", "knight");
        var adapter = CreateFactory().Create<ITestClrAdvance>(item);

        adapter.Advance(new Vector2(1, 0));
        adapter.Advance(new Vector2(1, 0));
        adapter.Advance(new Vector2(1, 0));

        Assert.Equal(3, adapter.AdvanceCount);
        Assert.Equal(3, item.AdvanceCount);
    }

    [Fact]
    public void Unsupported_adapter_method_is_not_cached_and_throws_every_time()
    {
        var item = new GameItem("ship-1", "ship");
        var adapter = CreateFactory().Create<ITestCommandMoving>(item);

        Assert.Throws<NotSupportedException>(() => adapter.Move(new Vector2(1, 0)));
        Assert.Throws<NotSupportedException>(() => adapter.Move(new Vector2(1, 0)));
    }

    [Fact]
    public void Missing_property_throws_with_full_key()
    {
        var item = new GameItem("ship-1", "ship");
        var adapter = CreateFactory().Create<ITestMoving>(item);

        var exception = Assert.Throws<InvalidOperationException>(() => _ = adapter.Position);
        Assert.Contains(
            $"{typeof(ITestMoving).FullName}.{nameof(ITestMoving.Position)}",
            exception.Message);
    }
}
