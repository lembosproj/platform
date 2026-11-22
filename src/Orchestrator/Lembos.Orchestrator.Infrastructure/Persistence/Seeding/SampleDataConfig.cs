namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>Whether this instance should populate itself with the sample organization.</summary>
/// <remarks>
/// Off by default, so a deployment that says nothing gets an empty catalog, not invented teams and systems that nobody
/// can trust. A setting, not an environment check, because the integration tests want it on however the app host was
/// started.
/// </remarks>
public sealed class SampleDataConfig
{
    public const string SectionName = "SampleData";

    /// <summary>When true, the Orchestrator seeds <see cref="Northwind"/> after its own essential seeding.</summary>
    /// <remarks>
    /// Applied once: the seeder does nothing when it finds its data. Turning this off does not remove what was written.
    /// </remarks>
    public bool Enabled { get; set; }

    /// <summary>Where the local cloud emulator listens, written onto the connection of every seeded account.</summary>
    /// <remarks>
    /// Configured, because the worker reaches the emulator by container DNS, and only the app host knows that name. A
    /// present value also marks these accounts as emulated, so clearing it points a sample installation at something
    /// real.
    /// </remarks>
    public string? EmulatorEndpointUrl { get; set; } = "https://floci-aws-lembos.dev.localhost:4566";

    /// <summary>
    /// The role the seeded AWS accounts are reached as, which the app host makes in the emulator once it is ready.
    /// </summary>
    /// <remarks>
    /// When null, they are reached with the emulator's deployer key instead. That is enough for every AWS call, but
    /// Floci 2.x refuses a cluster token signed with it, so a slot's namespace and a chart's release could not be made.
    /// </remarks>
    public string? EmulatorRoleArn { get; set; }

    /// <summary>
    /// Where the local Azure emulator listens: Entra's sign-in and Resource Manager, for the seeded subscription.
    /// </summary>
    /// <remarks>
    /// When null, no Azure subscription is seeded, because one with no emulator would only fail its check.
    /// </remarks>
    public string? AzureEmulatorEndpointUrl { get; set; } = "https://floci-az-lembos.dev.localhost:4577";

    /// <summary>
    /// Where the local GCP emulator listens: the token exchange and Resource Manager, for the seeded project. Plain
    /// HTTP, because the emulator serves no TLS. When null, no GCP project is seeded.
    /// </summary>
    public string? GcpEmulatorEndpointUrl { get; set; } = "http://floci-gcp-lembos.dev.localhost:4588";

    /// <summary>
    /// A session on the local webhook catcher, which the root group's webhook points at. When null, no webhook is
    /// seeded.
    /// </summary>
    /// <remarks>
    /// The catcher does for events what MailPit does for mail. Only the app host sets it, because a webhook pointed at
    /// an address that nothing serves would only fail its test event.
    /// </remarks>
    public string? WebhookTesterUrl { get; set; }
}
