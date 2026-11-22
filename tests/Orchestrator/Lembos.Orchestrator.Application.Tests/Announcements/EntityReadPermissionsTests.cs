using System.Reflection;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;

namespace Lembos.Orchestrator.Application.Tests.Announcements;

/// <summary>
/// The table that decides who may hear about what, held against the vocabulary it is spelled in.
/// </summary>
[TestClass]
public class EntityReadPermissionsTests
{
    private static IReadOnlyList<string> CataloguedTypes { get; } =
    [
        .. typeof(CatalogEntityTypes).Assembly
            .GetTypes()
            .Where(type => type is { IsAbstract: true, IsSealed: true } && type.Name.EndsWith("EntityTypes", StringComparison.Ordinal))
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
    ];

    // Why: a type with no read permission is announced to nobody — the subscription withholds rather than
    // refuses — so the pages of a newly catalogued aggregate would be the ones that stopped keeping up,
    // silently. Core cannot see the Domain's catalogues, so this is what holds the two spellings together.
    [TestMethod]
    public void EveryCataloguedEntityType_HasAReadPermission()
    {
        Assert.IsNotEmpty(CataloguedTypes, "No entity type catalogues were found; this guard has nothing to check.");

        var unannounced = CataloguedTypes
            .Where(type => EntityReadPermissions.For(type) is null)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(
            unannounced,
            "Entity types no subscriber may hear about, because EntityReadPermissions names no permission for "
            + $"them: {string.Join(", ", unannounced)}.");
    }

    // Why: the other direction. A permission in the table that the closed set does not define could be
    // held by nobody, which withholds the type from everybody exactly as a missing entry would. And each is a read,
    // or one only a machine holds — anybody's inbox, heard by the Portal's watcher alone (ADR019) — never a write a
    // reader would have to be given to keep up.
    [TestMethod]
    public void EveryPermissionInTheTable_IsAKnownRead_OrAMachines()
    {
        foreach (var type in EntityReadPermissions.Types)
        {
            var permission = EntityReadPermissions.For(type)!;

            Assert.IsTrue(Permission.TryParse(permission, out var known), $"'{permission}' for '{type}' is not a permission.");
            Assert.IsTrue(
                known!.Action == "read" || known.IsInternal,
                $"'{permission}' for '{type}' is neither a read nor a machine's.");
        }
    }

    // Why: a permission the Portal's watcher lacks is a type the Portal is never told about. Its role is derived
    // from the closed set so this cannot drift, but it is the fact every page's keeping-up rests on.
    [TestMethod]
    public void ThePortalWatcher_HoldsEveryPermissionTheTableNames()
    {
        var held = BuiltInServiceAccounts.PortalWatcher.Roles
            .SelectMany(name => BuiltInRoles.All.Single(role => role.Name == name).Permissions)
            .Select(permission => permission.ToString())
            .ToHashSet(StringComparer.Ordinal);

        var missing = EntityReadPermissions.Types
            .Select(type => EntityReadPermissions.For(type)!)
            .Where(permission => !held.Contains(permission))
            .Distinct()
            .ToList();

        Assert.IsEmpty(missing, $"Permissions the Portal's watcher lacks: {string.Join(", ", missing)}.");
    }

    // Why: computed once per subscription and consulted per event, so it has to answer with exactly the
    // types the permissions read — a reader of components hears about components and not about users.
    [TestMethod]
    public void ReadableWith_NamesTheTypesThePermissionsRead()
    {
        var readable = EntityReadPermissions.ReadableWith([PermissionNames.CatalogComponentsRead, PermissionNames.AutomationWorkflowsRead]);

        Assert.Contains("component", readable);
        Assert.Contains("state-file", readable);
        Assert.DoesNotContain("user", readable);
    }
}
