using Lembos.Orchestrator.Application.Delivery.Instances;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

// What a tool works from at an instance: an interface, and one type per tool with only what that tool was handed. A
// reader asks for each with a fragment, so a chart's work is never offered a state address as null.

/// <summary>
/// What a tool works from at an instance, worked out by its group's first step (ADR012). Read with a fragment per
/// tool.
/// </summary>
[InterfaceType<ToolContextModel>]
public static partial class ToolContextNode;

/// <summary>What every module tool works from: its state, the address it keeps it at, its providers' targets.</summary>
[InterfaceType<ModuleContextModel>]
public static partial class ModuleContextNode;

[ObjectType<TerraformContextModel>]
public static partial class TerraformContextNode;

[ObjectType<OpenTofuContextModel>]
public static partial class OpenTofuContextNode;

[ObjectType<HelmContextModel>]
public static partial class HelmContextNode;
