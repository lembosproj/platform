using Lembos.Core.Authorization;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.ServiceDefaults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

[TestClass]
public class DirectoryRoleBindingsConfigTests
{
    private static DirectoryRoleBindingsConfig Binding(string role) =>
        new() { ["platform-team"] = role };

    // Why: a group bound to Executor would put a usable cloud credential in the hands of everyone in the
    // team. The Orchestrator skips the role and Identity withholds the permissions, so without this the only
    // symptom is a team onboarded with less than the configuration says — and nobody told why.
    [TestMethod]
    public void BindingAGroupToAMachineRole_IsRefusedAtStartup()
    {
        foreach (var role in new[] { BuiltInRoles.ExecutorName, BuiltInRoles.ProvisionerName, BuiltInRoles.ReconcilerName })
        {
            var failures = Binding(role).Validate().ToList();

            Assert.HasCount(1, failures, $"Binding a group to '{role}' was accepted.");
            Assert.Contains("only a service account may hold", failures[0]);
        }
    }

    // Why: the refusal must not catch the roles a directory exists to confer.
    [TestMethod]
    public void BindingAGroupToAPersonRole_IsAccepted()
    {
        foreach (var role in new[] { BuiltInRoles.ContributorName, BuiltInRoles.MaintainerName, BuiltInRoles.AdministratorName })
            Assert.IsEmpty(Binding(role).Validate(), $"Binding a group to '{role}' was refused.");
    }

    // Why: the list of accepted values is what an operator corrects a typo from, so it must not offer the
    // roles a binding would then refuse.
    [TestMethod]
    public void AnUnknownRole_ListsOnlyTheRolesAGroupMayConfer()
    {
        var failure = Binding("Contributer").Validate().Single();

        Assert.Contains(BuiltInRoles.ContributorName, failure);
        Assert.DoesNotContain(BuiltInRoles.ExecutorName, failure);
    }

    // Why: the app host and the chart write a binding as Directory:RoleBindings:<group>, and the loader refuses
    // a key its type does not have. When the type wanted one more level, every Worker given a binding stopped
    // at startup, and no test read the setting the way an installation writes it.
    [TestMethod]
    public void ABindingWrittenAsAnInstallationWritesIt_IsRead()
    {
        // Given
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{DirectoryRoleBindingsConfig.SectionName}:platform-team"] = BuiltInRoles.MaintainerName
        });

        // When
        var bindings = builder.LoadConfiguration(load =>
            load.Add<DirectoryRoleBindingsConfig>(DirectoryRoleBindingsConfig.SectionName, required: false));

        // Then
        Assert.AreEqual(BuiltInRoles.MaintainerName, bindings["platform-team"]);
        Assert.HasCount(1, bindings);
    }
}
