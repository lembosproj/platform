namespace Lembos.Core.Authorization;

/// <summary>
/// The permissions that only the platform's own machines hold, as compile-time constants, one class per use.
/// </summary>
/// <remarks>
/// They guard the platform doing its own work, so no role a person holds may grant one and Identity never puts one in a
/// person's token (ADR006). Every value starts with the <see cref="Scope"/> scope, so its name alone shows that it is
/// one of these. A built-in machine role is assembled from the uses its work needs.
/// </remarks>
public static class InternalPermissionNames
{
    public const string Scope = "internal";

    /// <summary>Running the work a workflow lays out (ADR012).</summary>
    public static class Execution
    {
        /// <summary>Publishing a step's live log, as its tool prints it (ADR013).</summary>
        public const string Logs = "internal:execution:logs";

        /// <summary>
        /// A session in the cloud account or cluster that a group's step targets — a usable secret (ADR011).
        /// </summary>
        public const string TargetSessions = "internal:execution:target-sessions";

        /// <summary>
        /// The state the platform keeps for an instance: the access given to a group's tool, which is a usable secret,
        /// and the reads and writes made with it (ADR012).
        /// </summary>
        public const string State = "internal:execution:state";

        /// <summary>
        /// The credential that a group's or a check's module or chart is fetched with — a usable secret (ADR018).
        /// </summary>
        public const string SourceCredentials = "internal:execution:source-credentials";

        /// <summary>
        /// Moving a workflow's steps — started, failed, skipped, inactive, interrupted — reading the steps it runs, and
        /// starting and ending its attempts (ADR012).
        /// </summary>
        public const string Workflows = "internal:execution:workflows";
    }

    /// <summary>Checking that what the platform reaches answers, and recording the result.</summary>
    public static class Checks
    {
        /// <summary>What a credential presents, for the check that tries it — a usable secret.</summary>
        public const string Material = "internal:checks:material";

        /// <summary>
        /// What a check of a credential, a target or a blueprint version found, and the interface a source declares.
        /// </summary>
        public const string Record = "internal:checks:record";
    }

    /// <summary>
    /// Reading the directory that people are provisioned from, and keeping their accounts up to date (ADR010).
    /// </summary>
    public static class Directory
    {
        /// <summary>The directory's credential, narrowed to reading it — a usable secret.</summary>
        public const string Credential = "internal:directory:credential";

        /// <summary>Registering who the directory names, and recording a departure and a first sign-in.</summary>
        public const string People = "internal:directory:people";

        /// <summary>The result of a read of the directory, recorded on the credential it was read with.</summary>
        public const string Reads = "internal:directory:reads";

        /// <summary>The accounts people and machines sign in with, which Identity keeps.</summary>
        public const string Accounts = "internal:directory:accounts";
    }

    /// <summary>Telling people what waits on them, past their inbox (ADR019).</summary>
    public static class Notifications
    {
        /// <summary>
        /// What a destination is owed and the result of sending it, and the codes that connect a destination.
        /// </summary>
        public const string Send = "internal:notifications:send";

        /// <summary>The Slack app's token or the Teams bot's — a usable secret.</summary>
        public const string ChatCredential = "internal:notifications:chat-credential";

        /// <summary>The mail relay's login — a usable secret.</summary>
        public const string MailRelay = "internal:notifications:mail-relay";

        /// <summary>
        /// The account email that Identity owes. Each message carries a link that opens the account it names, so
        /// reading one is holding a credential.
        /// </summary>
        public const string AccountMail = "internal:notifications:account-mail";
    }

    /// <summary>Sending a group's webhooks what they subscribed to (ADR020).</summary>
    public static class Webhooks
    {
        /// <summary>
        /// Owing each webhook the events about what its group owns. Only the platform's own in-process code uses it.
        /// </summary>
        public const string Publish = "internal:webhooks:publish";

        /// <summary>What a webhook is owed, the test event that connects it, and what its endpoint answered.</summary>
        public const string Send = "internal:webhooks:send";

        /// <summary>A webhook's signing key — a usable secret.</summary>
        public const string SigningKey = "internal:webhooks:signing-key";
    }

    /// <summary>
    /// Recording what is actually running, against what was asked for, and asking for the drift checks that find it.
    /// </summary>
    public static class Reconciliation
    {
        public const string Observe = "internal:reconciliation:observe";
    }

    /// <summary>Removing what has outlived how long the platform keeps it.</summary>
    public static class Retention
    {
        public const string AuditLog = "internal:retention:audit-log";

        public const string Transcripts = "internal:retention:transcripts";

        public const string WebhookDeliveries = "internal:retention:webhook-deliveries";

        public const string DriftChecks = "internal:retention:drift-checks";
    }

    /// <summary>Following what changes, for the Portal's pages.</summary>
    public static class Watching
    {
        /// <summary>
        /// Receiving a notice when anybody's inbox changes, so one stream per Portal pod carries every bell. A person
        /// receives only their own, as themselves.
        /// </summary>
        public const string Inboxes = "internal:watching:inboxes";
    }
}
