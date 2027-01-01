using HotChocolate;
using HotChocolate.Execution;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.GraphQL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>An exception the API does not recognise is hidden from the caller and written to the host's log.</summary>
[TestClass]
public class UnexpectedErrorTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: Hot Chocolate builds the error filter in a container of its own. Given a logger from there, the filter wrote
    // the exception nowhere, so "Unexpected error." reached the reader and nothing said what had failed.
    [TestMethod]
    public async Task AnUnexpectedError_IsHiddenFromTheCaller_AndWrittenToTheHostsLog()
    {
        // Given
        var log = new RecordingLog();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders().AddProvider(log);
        builder.Services.AddAuthorization();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();
        using var host = builder.Build();

        var executor = await host.Services.GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(cancellationToken: TestContext.CancellationToken);
        var failure = new InvalidOperationException("a detail for the operator");

        // When
        var told = executor.Schema.Services.GetServices<IErrorFilter>().Aggregate(
            ErrorBuilder.New().SetMessage("raw").SetException(failure).Build(),
            (error, filter) => filter.OnError(error));

        // Then
        Assert.AreEqual("Unexpected error.", told.Message);
        Assert.IsNull(told.Exception);
        Assert.Contains(failure, log.Exceptions);
    }

    private sealed class RecordingLog : ILoggerProvider, ILogger
    {
        public List<Exception?> Exceptions { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Exceptions.Add(exception);

        public void Dispose() { }
    }
}
