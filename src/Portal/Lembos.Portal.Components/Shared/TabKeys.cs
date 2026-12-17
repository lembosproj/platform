namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What a detail page's tabs are called in the URL, as in <c>?tab=audit</c>.
/// </summary>
/// <remarks>
/// Words, not positions. A position names a different tab whenever a tab is added, removed or shown only sometimes.
/// For example, an execution target that generates others has one more tab than a target that was generated. A
/// numbered link then opens the wrong tab without any sign of it. Spelling the keys once here also lets one page link
/// to another page's tab without knowing its layout.
/// </remarks>
public static class TabKeys
{
    public const string Overview = "overview";

    /// <summary>
    /// An entity's documentation, read from its team's repository: its pages beside the one open, which the URL names.
    /// </summary>
    public const string Docs = "docs";
    public const string Audit = "audit";

    public const string Versions = "versions";
    public const string Releases = "releases";

    /// <summary>
    /// A subject's work at its instances: a row per workflow, with one workflow's details beside the rows.
    /// </summary>
    public const string Activity = "activity";
    public const string Artifacts = "artifacts";
    public const string Distribution = "distribution";

    /// <summary>
    /// An environment's slots, each with its state, the actions done to it and what it hosts. The matching tab for a
    /// component is Distribution.
    /// </summary>
    public const string Allocation = "allocation";
    public const string Dependencies = "dependencies";
    public const string UsedBy = "used-by";
    public const string Contents = "contents";
    public const string Instances = "instances";
    /// <summary>
    /// An instance's inputs: the values it was applied with, compared with the values it would be applied with now.
    /// </summary>
    public const string Inputs = "inputs";

    /// <summary>An instance's outputs: what the deployment in place now published, as its run recorded it.</summary>
    public const string Outputs = "outputs";

    /// <summary>What is deployed at an instance, as the latest drift check found it.</summary>
    public const string WhatStands = "what-stands";
    public const string Deploys = "deploys";
    public const string Generated = "generated";

    public const string Members = "members";
    public const string Subgroups = "subgroups";
    public const string Groups = "groups";
    public const string Roles = "roles";
    public const string Permissions = "permissions";

    /// <summary>A group's webhooks: its own endpoints, which receive its events, signed (ADR020).</summary>
    public const string Webhooks = "webhooks";

    /// <summary>The settings of a person's inbox: where each topic reaches them.</summary>
    public const string Settings = "settings";
    public const string Reach = "reach";
}
