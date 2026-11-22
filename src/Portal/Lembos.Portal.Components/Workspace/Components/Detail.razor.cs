using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Workspace.Components;

// Declared here as well as by @inherits, because dotnet format does not run the Razor generator: without it, format
// cannot see the page or the Id it inherits, and refuses the test that renders it.
public partial class Detail : VersionedEntityDetailPageBase<IGetComponent_Component, IGetComponentDelivery_Spec_Versions>;
