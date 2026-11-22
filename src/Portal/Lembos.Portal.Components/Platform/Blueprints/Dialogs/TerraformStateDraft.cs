using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// Where a Terraform level keeps its state, as the tool sheet edits it. The draft holds every backend's fields at once,
/// so choosing another backend and coming back keeps what was typed. Only the chosen backend's fields are sent.
/// </summary>
public sealed class TerraformStateDraft
{
    public TerraformStateType Type { get; set; } = TerraformStateType.Platform;

    public string? S3Key { get; set; }

    public string? Prefix { get; set; }

    public bool Lockfile { get; set; }

    public string? LockTable { get; set; }

    public string? KubernetesKey { get; set; }

    public string? Namespace { get; set; }

    public string? AzureKey { get; set; }

    /// <summary>
    /// Where in the container an Azure level's state sits. It is kept apart from the S3 prefix, so switching backends
    /// keeps each one.
    /// </summary>
    public string? AzurePrefix { get; set; }

    public string? GcsKey { get; set; }

    /// <summary>
    /// Where in the bucket a Cloud Storage level's state sits. It is kept apart from the other prefixes, so switching
    /// backends keeps each one.
    /// </summary>
    public string? GcsPrefix { get; set; }

    /// <summary>The draft of what a level says now. When the level says nothing, the draft uses the platform.</summary>
    public static TerraformStateDraft From(ITerraformStateFields? state) => state switch
    {
        IS3StateFields s3 => new TerraformStateDraft
        {
            Type = TerraformStateType.S3,
            S3Key = s3.Key,
            Prefix = s3.Prefix,
            Lockfile = s3.Lock.Type == S3StateLockType.Lockfile,
            LockTable = (s3.Lock as IDynamoTableLockFields)?.Table
        },
        IKubernetesStateFields kubernetes => new TerraformStateDraft
        {
            Type = TerraformStateType.Kubernetes,
            KubernetesKey = kubernetes.Key,
            Namespace = kubernetes.Namespace
        },
        IAzureRmStateFields azure => new TerraformStateDraft
        {
            Type = TerraformStateType.AzureRm,
            AzureKey = azure.Key,
            AzurePrefix = azure.Prefix
        },
        IGcsStateFields gcs => new TerraformStateDraft
        {
            Type = TerraformStateType.Gcs,
            GcsKey = gcs.Key,
            GcsPrefix = gcs.Prefix
        },
        _ => new TerraformStateDraft()
    };

    public TerraformStateInput ToInput() => Type switch
    {
        TerraformStateType.S3 => new TerraformStateInput
        {
            Type = nameof(TerraformStateType.S3),
            Key = Trimmed(S3Key),
            Prefix = Trimmed(Prefix),
            Lockfile = Lockfile,
            LockTable = Lockfile ? null : Trimmed(LockTable)
        },
        TerraformStateType.Kubernetes => new TerraformStateInput
        {
            Type = nameof(TerraformStateType.Kubernetes),
            Key = Trimmed(KubernetesKey),
            Namespace = Trimmed(Namespace)
        },
        TerraformStateType.AzureRm => new TerraformStateInput
        {
            Type = nameof(TerraformStateType.AzureRm),
            Key = Trimmed(AzureKey),
            Prefix = Trimmed(AzurePrefix)
        },
        TerraformStateType.Gcs => new TerraformStateInput
        {
            Type = nameof(TerraformStateType.Gcs),
            Key = Trimmed(GcsKey),
            Prefix = Trimmed(GcsPrefix)
        },
        _ => new TerraformStateInput { Type = nameof(TerraformStateType.Platform) }
    };

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
