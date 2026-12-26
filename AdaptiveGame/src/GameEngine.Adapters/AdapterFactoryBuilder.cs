using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>Удобная точка сборки адаптеров для demo/tests.</summary>
public static class AdapterFactoryBuilder
{
    public static DispatchProxyAdapterFactory Create(params Assembly[] policyAssemblies)
    {
        var registry = new PropertyStrategyRegistry();
        registry.RegisterFromAssemblies(policyAssemblies);
        return new DispatchProxyAdapterFactory(new GameItemPropertyAccessor(registry));
    }
}
