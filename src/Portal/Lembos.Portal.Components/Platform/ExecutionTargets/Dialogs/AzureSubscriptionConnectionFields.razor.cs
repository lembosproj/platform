namespace Lembos.Portal.Components.Platform.ExecutionTargets.Dialogs;

// Declared here as well as by @inherits, because dotnet format does not run the Razor generator: without it, format
// cannot see the Draft it inherits, and refuses the test that renders it.
public partial class AzureSubscriptionConnectionFields : TargetConnectionFieldsBase<AzureSubscriptionConnectionDraft>;
