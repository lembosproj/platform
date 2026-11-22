namespace Lembos.Core.Automation;

/// <summary>What one predefined step of a workflow does, each with a report of its own shape (ADR012).</summary>
public enum WorkflowStepType
{
    /// <summary>
    /// Opens a session against an execution target and asks it something that only a live session answers.
    /// </summary>
    ProbeTarget = 1,

    /// <summary>Asks a credential's issuer who it signs in as.</summary>
    VerifyIdentity = 2,

    /// <summary>Reads a source host the credential is named for, as a fetch would.</summary>
    ProbeSourceAccess = 3,

    /// <summary>Reads the directory the credential is named for, as a sync would.</summary>
    ReadDirectory = 4,

    /// <summary>Fetches a blueprint version's artifact, or a draft's proposed one, and resolves its digest.</summary>
    FetchArtifact = 5,

    /// <summary>Reads what a fetched module or chart takes and publishes.</summary>
    ReadInterface = 6,

    /// <summary>Stores what was read, in batches, on the version's level.</summary>
    RecordInterface = 7,

    /// <summary>Brings a draft level's inputs or outputs to what its module declares.</summary>
    ImportInterface = 8,

    /// <summary>
    /// Resolves what a place's tool works from as its group starts: the target it runs against, its state and
    /// providers, and the values it is given.
    /// </summary>
    ResolveConfiguration = 9,

    /// <summary>Prepares the tool's workspace: its source fetched and its providers and state backend set up.</summary>
    Init = 10,

    /// <summary>Works out what applying would change, and changes nothing.</summary>
    Plan = 11,

    /// <summary>
    /// Asks the policies that apply at its checkpoints what they decide about what is about to happen. Then it waits
    /// for the people they ask to approve, or for one of them to say no.
    /// </summary>
    EvaluatePolicy = 12,

    /// <summary>Plans again, checks the plan is the one that was approved, and applies it.</summary>
    Apply = 13,

    /// <summary>Reads what a Terraform module published once it was applied.</summary>
    ReadOutputs = 14,

    /// <summary>Renders a Helm chart's manifest from its values.</summary>
    Render = 15,

    /// <summary>Compares a rendered manifest with what is installed, and changes nothing.</summary>
    Diff = 16,

    /// <summary>
    /// Renders and compares again, checks the change is the one that was approved, and installs or upgrades the
    /// release.
    /// </summary>
    Upgrade = 17,

    /// <summary>Reads the status of a Helm release once it was installed or upgraded.</summary>
    ReadStatus = 18,

    /// <summary>Waits for the grace period that a retention policy gives before an instance is destroyed.</summary>
    AwaitGrace = 19,

    /// <summary>Plans the destroy again, checks the plan is the one that was approved, and destroys.</summary>
    Destroy = 20,

    /// <summary>Compares again, checks the change is the one that was approved, and uninstalls the release.</summary>
    Uninstall = 21,

    /// <summary>
    /// Ends the instance once what was there is gone: its deployment ends as decommissioned and its state is deleted.
    /// </summary>
    Decommission = 22,

    /// <summary>Waits while placements are still in a slot, and passes when the last one has left.</summary>
    AwaitEmpty = 23,

    /// <summary>
    /// Waits for its turn: until the earlier work on its environment has finished, and no other work holds a level it
    /// builds.
    /// </summary>
    AwaitQueue = 24,

    /// <summary>
    /// Waits until a release may deploy at its destination: nothing frozen or suspended there, the environment not
    /// being built, no other work at its instances, and its turn in the destination's queue.
    /// </summary>
    AwaitDestination = 25,

    /// <summary>
    /// Passes once everything a release does in an environment has passed — its slots deployed and its placements
    /// taken away — so the environments after it may be entered.
    /// </summary>
    ExitDestination = 26,

    /// <summary>
    /// Asks the instance's tool what changed outside it since it last applied: a Terraform plan that only refreshes,
    /// which lists each resource changed or gone.
    /// </summary>
    CheckDrift = 27
}
