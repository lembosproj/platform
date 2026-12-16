using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Credentials.Dialogs;

/// <summary>
/// What every type's fields component takes: the draft it edits, the sheet's refusals, and what the sheet already asks.
/// </summary>
/// <remarks>
/// There is one component for each type the Portal registers, each with only its type's fields and its own secret, so a
/// sheet never offers a field that the server would refuse or ignore. Registering and rotating share these components,
/// because rotating replaces exactly these fields together.
/// </remarks>
public abstract class CredentialFieldsBase<TDraft> : ComponentBase where TDraft : CredentialDraft
{
    protected const string EmulatorHelp =
        "Only for an emulator such as LocalStack, which STS is then asked at. Leave empty for AWS itself — GovCloud and "
        + "China included, which are a partition, not an emulator.";

    protected const string PartitionHelp = "Where it was issued. A key from one partition is not accepted in another.";

    protected const string ServerHelp = "The API server that issued it — https://k8s.acme.com:6443 — which is asked who it is.";

    protected const string AuthorityHelp = "Base64 PEM. Only when no public CA signed the server's certificate.";

    [Parameter, EditorRequired] public TDraft Draft { get; set; } = null!;

    /// <summary>
    /// The sheet's refusals, keyed by where each field sits in its command — <c>Credential.AwsRole.RoleArn</c>.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    /// <summary>
    /// Where the credential sits in the sheet's command: <c>Credential</c>, or <c>Credential.New.Credential</c> in a
    /// target's command.
    /// </summary>
    [Parameter] public string ErrorPath { get; set; } = "Credential";

    /// <summary>
    /// Whether the sheet already asks where it was issued — a target's emulator, or its server and CA — so that it is
    /// not asked twice.
    /// </summary>
    [Parameter] public bool IssuerGiven { get; set; }

    /// <summary>
    /// Whether its cloud is already fixed. A rotation keeps the cloud it was issued in, and a target's credential uses
    /// the target's cloud.
    /// </summary>
    [Parameter] public bool CloudGiven { get; set; }

    /// <summary>Whether <paramref name="field"/>, as the input names it, was refused.</summary>
    protected bool Refused(string field) => Errors.Has(Key(field));

    /// <summary>Why <paramref name="field"/> was refused, in the server's words.</summary>
    protected string? Refusal(string field) => Errors.First(Key(field));

    /// <summary>The id of the field's refusal as drawn, which the field names so a screen reader reads both.</summary>
    protected string RefusalId(string field) => Errors.IdOf(Key(field));

    /// <summary>
    /// Whether to ask for the partition. It is not asked for when the sheet or the credential already fixes it.
    /// </summary>
    protected bool AsksCloud => !IssuerGiven && !CloudGiven;

    private string Key(string field) => $"{ErrorPath}.{Draft.Type}.{field}";
}
