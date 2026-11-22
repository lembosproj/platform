using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>What a blueprint's target generation offers, read from the server's rules of each type of target.</summary>
[TestClass]
public class TargetGenerationChoicesTests
{
    private static IExecutionTargetTypeRulesFields Type(ExecutionTargetType type, params object[] methods) =>
        Stub.Of<IExecutionTargetTypeRulesFields>(new
        {
            Type = type,
            Methods = Stub.ListFor<IExecutionTargetTypeRulesFields>("Methods", methods)
        });

    private static object Method(CredentialMethod method, ExecutionTargetType? exchangesFrom = null, params string[] fields) =>
        new { Method = method, ExchangesFrom = exchangesFrom, GeneratedFields = (IReadOnlyList<string>)fields };

    // Why: a generated target stores no credential, so only an exchange may be offered; and the fields it maps are the
    // server's, so an exchange the server adds is offered with its fields and nothing here changes.
    [TestMethod]
    public void OnlyATypeWithAnExchange_IsOffered_WithTheFieldsTheServerGivesIt()
    {
        // Given
        var choices = new TargetGenerationChoices(
        [
            Type(ExecutionTargetType.AwsAccount, Method(CredentialMethod.AwsStaticKeys)),
            Type(ExecutionTargetType.KubernetesCluster,
                Method(CredentialMethod.KubeConfig),
                Method(CredentialMethod.EksIamTokenExchange, ExecutionTargetType.AwsAccount, "serverUrl", "clusterName"))
        ]);

        // Then
        Assert.AreSequenceEqual(["KubernetesCluster"], choices.Types.ToList());
        Assert.AreSequenceEqual(["EksIamTokenExchange"], choices.MethodsFor("KubernetesCluster").ToList());
        Assert.AreSequenceEqual(
            ["serverUrl", "clusterName"], choices.FieldsFor("KubernetesCluster", "EksIamTokenExchange").ToList());
        Assert.IsEmpty(choices.FieldsFor("KubernetesCluster", "KubeConfig"));
    }
}
