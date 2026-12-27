using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace GameEngine.ArchTests.Architecture;

/// <summary>Тип, объявленный в сборке, и имена его членов.</summary>
internal sealed record DefinedType(string FullName, IReadOnlyList<string> MemberNames);

/// <summary>Ссылка на тип из другой сборки (по метаданным, без загрузки сборки).</summary>
internal sealed record ExternalTypeReference(string AssemblyName, string FullName);

internal sealed record AssemblyMetadata(
    string AssemblyName,
    IReadOnlyList<string> AssemblyReferences,
    IReadOnlyList<DefinedType> DefinedTypes,
    IReadOnlyList<ExternalTypeReference> ExternalTypes);

/// <summary>
/// Чтение метаданных сборок через System.Reflection.Metadata (входит в BCL).
/// Даёт IL-уровень проверки: имена типов/членов и реально используемые внешние
/// типы, независимо от расположения исходников.
/// </summary>
internal static class AssemblyMetadataReader
{
    internal static AssemblyMetadata Read(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        var reader = peReader.GetMetadataReader();

        var assemblyName = reader.GetString(reader.GetAssemblyDefinition().Name);

        var assemblyReferences = reader.AssemblyReferences
            .Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name))
            .ToArray();

        var definedTypes = reader.TypeDefinitions
            .Select(handle => ReadDefinedType(reader, handle))
            .ToArray();

        var externalTypes = reader.TypeReferences
            .Select(handle => reader.GetTypeReference(handle))
            .Where(reference => reference.ResolutionScope.Kind == HandleKind.AssemblyReference)
            .Select(reference => new ExternalTypeReference(
                reader.GetString(reader.GetAssemblyReference(
                    (AssemblyReferenceHandle)reference.ResolutionScope).Name),
                ComposeName(reader.GetString(reference.Namespace), reader.GetString(reference.Name))))
            .ToArray();

        return new AssemblyMetadata(assemblyName, assemblyReferences, definedTypes, externalTypes);
    }

    internal static AssemblyMetadata ReadAssembly(Assembly assembly) => Read(assembly.Location);

    private static DefinedType ReadDefinedType(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var definition = reader.GetTypeDefinition(handle);
        var name = reader.GetString(definition.Name);
        var ns = reader.GetString(definition.Namespace);
        var fullName = ComposeName(ns, name);

        if (definition.IsNested)
        {
            var declaring = definition.GetDeclaringType();
            fullName = ComposeName(reader.GetString(reader.GetTypeDefinition(declaring).Namespace), fullName);
        }

        var members = definition.GetMethods()
            .Select(method => reader.GetString(reader.GetMethodDefinition(method).Name))
            .Concat(definition.GetFields()
                .Select(field => reader.GetString(reader.GetFieldDefinition(field).Name)))
            .Concat(definition.GetProperties()
                .Select(property => reader.GetString(reader.GetPropertyDefinition(property).Name)))
            .ToArray();

        return new DefinedType(fullName, members);
    }

    private static string ComposeName(string ns, string name) =>
        string.IsNullOrEmpty(ns) ? name : ns + "." + name;
}
