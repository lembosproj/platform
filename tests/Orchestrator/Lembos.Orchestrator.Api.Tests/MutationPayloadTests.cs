using System.Security.Claims;
using DispatchR;
using DispatchR.Abstractions.Send;
using DispatchR.Abstractions.Stream;
using HotChocolate;
using HotChocolate.Execution;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.GraphQL;
using Lembos.ServiceDefaults.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// A mutation's refusal comes back in its payload, and anything else stays a GraphQL error (ADR009). Run through the
/// real schema, with a mediator that throws what a handler would.
/// </summary>
[TestClass]
public class MutationPayloadTests
{
    private const string CreateApi = """
        mutation {
          createApi(input: {
            name: "checkout/cart-api", type: "OpenApi", lifecycle: "production",
            ownerId: "01a1eed7-0000-7000-8000-000000000001"
          }) {
            api { id }
            errors {
              __typename
              ... on Error { message }
              ... on ValidationError { fieldErrors { field messages } }
            }
          }
        }
        """;

    // Why: a refusal the caller acts on must reach it as a typed error it can read, not as a GraphQL error that a
    // client which branches on the payload never looks at.
    [TestMethod]
    public async Task ARuleViolation_IsAnErrorInThePayload()
    {
        var result = await RunAsync(new RuleViolationException("An Api named checkout/cart-api already exists.", new InvalidOperationException("domain")));

        Assert.IsEmpty(result.Errors ?? [], result.Json);
        var json = result.Json;
        StringAssert.Contains(json, "\"__typename\": \"RuleViolationError\"");
        StringAssert.Contains(json, "already exists");
        StringAssert.Contains(json, "\"api\": null");
    }

    // Why: a form points at the fields that were refused. Without them, the form can show only one general sentence
    // above all its fields.
    [TestMethod]
    public async Task AValidationFailure_NamesItsFieldsInThePayload()
    {
        var result = await RunAsync(new ValidationException(new Dictionary<string, string[]>
        {
            ["Name"] = ["Name is required."]
        }));

        Assert.IsEmpty(result.Errors ?? [], result.Json);
        var json = result.Json;
        Assert.Contains("\"__typename\": \"ValidationError\"", json);
        Assert.Contains("\"field\": \"Name\"", json);
    }

    // Why: an unexpected exception's message can hold anything, such as a connection string. Caught into the payload,
    // it would be returned to the caller rather than logged and replaced.
    [TestMethod]
    public async Task AnUnexpectedFailure_IsStillAGraphQLError()
    {
        var result = await RunAsync(new InvalidOperationException("connection string with a secret"));

        Assert.IsNotNull(result.Errors);
        Assert.AreEqual("UNEXPECTED", result.Errors[0].Code);
        Assert.DoesNotContain("secret", result.Json);
    }

    public TestContext TestContext { get; set; } = null!;

    private sealed record Outcome(string Json, IReadOnlyList<HotChocolate.IError>? Errors);

    private async Task<Outcome> RunAsync(Exception refusal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddLogging();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddSingleton<IAuthorizationHandler, AllowEverything>();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();
        builder.Services.AddSingleton<IMediator>(new Refusing(refusal));

        var executor = await builder.Build().Services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(cancellationToken: TestContext.CancellationToken);

        var request = OperationRequestBuilder.New()
            .SetDocument(CreateApi)
            .SetGlobalState(nameof(ClaimsPrincipal), new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "a-caller")], "test")))
            .Build();

        var executed = await executor.ExecuteAsync(request, TestContext.CancellationToken);
        var result = executed.ExpectOperationResult();
        return new Outcome(executed.ToJson(), result.Errors);
    }

    private sealed class AllowEverything : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            foreach (var requirement in context.PendingRequirements.ToList())
                context.Succeed(requirement);

            return Task.CompletedTask;
        }
    }

    private sealed class Refusing(Exception refusal) : IMediator
    {
        TResponse IMediator.Send<TRequest, TResponse>(IRequest<TRequest, TResponse> request, CancellationToken cancellationToken) =>
            throw refusal;

        IAsyncEnumerable<TResponse> IMediator.CreateStream<TRequest, TResponse>(
            IStreamRequest<TRequest, TResponse> request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        ValueTask IMediator.Publish<TNotification>(TNotification request, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        ValueTask IMediator.Publish(object request, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
