namespace Lembos.Components.Icons;

/// <summary>
/// One glyph per domain concept, named after the concept rather than after the picture.
/// </summary>
/// <remarks>
/// A screen asks for <see cref="Component"/>, not for a brick, so changing a concept's icon is one edit here. The
/// concepts a reader comes to Lembos for are drawn for it (<see cref="LembosGlyphs"/>), so they read as this product
/// and not as a stock set. The rest is from Phosphor, whose action and state icons people already know. Both draw their
/// lines 1.5 units wide, because two weights side by side look like two products. The duotone weight lets a concept on
/// its tinted tile sit beside a vendor's full-colour mark (<see cref="LembosBrands"/>) without looking fainter.
/// <para>
/// Most of these concepts have no screen yet. They are declared so that a later screen uses the glyph chosen here.
/// </para>
/// </remarks>
public static class LembosIcons
{
    // ── Portal modules ──
    // Drawn from Greek shipbuilding, where the product's name comes from, because a module is a place in the Portal and
    // not a thing in it. The concepts inside a module are drawn the way the industry draws them, so they need no
    // explaining.
    public static readonly string Workspace = LembosGlyphs.Workbench.Duotone;
    public static readonly string Platform = LembosGlyphs.HullFrame.Duotone;
    public static readonly string Organization = LembosGlyphs.Crew.Duotone;

    /// <summary>A module's emblem, drawn faint under its list of kinds.</summary>
    public static class Emblem
    {
        public static readonly string Workspace = LembosGlyphs.Workbench.Silhouette;
        public static readonly string Platform = LembosGlyphs.HullFrame.Silhouette;
        public static readonly string Organization = LembosGlyphs.Crew.Silhouette;
    }

    // ── Catalog ──
    public static readonly string BusinessDomain = LembosGlyphs.BusinessDomain.Duotone;
    public static readonly string SoftwareSystem = LembosGlyphs.SoftwareSystem.Duotone;
    public static readonly string Component = LembosGlyphs.Brick.Duotone;
    public static readonly string Api = LembosGlyphs.BallAndSocket.Duotone;
    public static readonly string Resource = LembosGlyphs.ManagedStore.Duotone;
    public static readonly string ApiSpecVersion = PhosphorGlyphs.Duotone.Scroll;
    public static readonly string CatalogDependency = LembosGlyphs.Linked.Duotone;
    public static readonly string BusinessDomainType = PhosphorGlyphs.Duotone.Tag;

    // ── Delivery ──
    public static readonly string Environment = LembosGlyphs.PipelineStage.Duotone;
    public static readonly string EnvironmentStage = PhosphorGlyphs.Duotone.FlowArrow;
    public static readonly string EnvironmentType = PhosphorGlyphs.Duotone.Tag;
    public static readonly string Slot = LembosGlyphs.Rack.Duotone;
    public static readonly string SlotDimension = PhosphorGlyphs.Duotone.GridNine;
    public static readonly string InstanceSpec = LembosGlyphs.OrderSheet.Duotone;
    public static readonly string InstanceTopology = PhosphorGlyphs.Duotone.TreeStructure;
    public static readonly string ResourceNeed = PhosphorGlyphs.Duotone.Wrench;
    public static readonly string SecretReference = PhosphorGlyphs.Duotone.Key;
    public static readonly string WorkloadInstance = LembosGlyphs.Drift.Duotone;
    public static readonly string DesiredState = LembosGlyphs.DashedTarget.Duotone;
    public static readonly string ObservedState = PhosphorGlyphs.Duotone.Eye;
    public static readonly string Rollout = LembosGlyphs.Route.Duotone;
    public static readonly string RolloutPlan = PhosphorGlyphs.Duotone.Path;
    public static readonly string RunStep = PhosphorGlyphs.Duotone.PlayCircle;
    public static readonly string ResolvedConfiguration = PhosphorGlyphs.Duotone.ListChecks;
    public static readonly string PolicyEvaluation = PhosphorGlyphs.Duotone.ShieldCheck;
    public static readonly string Release = LembosGlyphs.VersionTag.Duotone;
    public static readonly string ReleasePromotion = PhosphorGlyphs.Duotone.TrendUp;

    // ── Governance ──
    public static readonly string Policy = LembosGlyphs.Shield.Duotone;
    public static readonly string PolicyVersion = PhosphorGlyphs.Duotone.ShieldPlus;
    public static readonly string PolicyRule = LembosGlyphs.ShieldRule.Duotone;
    public static readonly string PolicyFact = PhosphorGlyphs.Duotone.Info;
    public static readonly string PolicyScope = PhosphorGlyphs.Duotone.Crosshair;
    public static readonly string PolicyEnforcement = PhosphorGlyphs.Duotone.LockKey;
    public static readonly string PolicyEvaluationPhase = PhosphorGlyphs.Duotone.Clock;
    public static readonly string PolicyFacts = PhosphorGlyphs.Duotone.ListBullets;
    public static readonly string PolicyRuleOutcome = PhosphorGlyphs.Duotone.CheckCircle;
    public static readonly string PolicyDecision = PhosphorGlyphs.Duotone.GitDiff;
    public static readonly string ExecutionTargetRule = LembosGlyphs.FilterFork.Duotone;
    public static readonly string EnvironmentScopeSelector = PhosphorGlyphs.Duotone.Funnel;
    public static readonly string ExecutionTargetRequirement = LembosGlyphs.HexCheck.Duotone;
    public static readonly string ExecutionTargetResolver = PhosphorGlyphs.Duotone.MagnifyingGlass;
    public static readonly string AuditLog = LembosGlyphs.Ledger.Duotone;

    // ── Infrastructure ──
    public static readonly string Blueprint = LembosGlyphs.TemplateSheet.Duotone;
    public static readonly string BlueprintVersion = PhosphorGlyphs.Duotone.Code;
    public static readonly string BlueprintType = PhosphorGlyphs.Duotone.Tag;
    public static readonly string BlueprintArtifactSource = LembosGlyphs.ParcelSource.Duotone;
    public static readonly string Tool = LembosGlyphs.Wrench.Duotone;
    public static readonly string ExecutionTargetTemplate = PhosphorGlyphs.Duotone.Files;
    public static readonly string BlueprintVersionAvailability = PhosphorGlyphs.Duotone.CloudCheck;
    public static readonly string ExecutionTarget = LembosGlyphs.Cluster.Duotone;
    public static readonly string Credential = LembosGlyphs.KeyAndSecret.Duotone;
    public static readonly string SourceAccess = LembosGlyphs.SourceKey.Duotone;
    public static readonly string Artifact = LembosGlyphs.Parcel.Duotone;
    public static readonly string ArtifactProvenance = LembosGlyphs.ParcelHistory.Duotone;

    // ── Organization ──
    public static readonly string Principal = PhosphorGlyphs.Duotone.UserCircle;
    public static readonly string User = LembosGlyphs.Person.Duotone;
    public static readonly string ServiceAccount = LembosGlyphs.Robot.Duotone;
    public static readonly string Group = LembosGlyphs.OrgChart.Duotone;
    public static readonly string Role = LembosGlyphs.KeyBadge.Duotone;
    public static readonly string Permission = LembosGlyphs.Ticket.Duotone;
    public static readonly string BuiltInRole = LembosGlyphs.KeyBadge.Duotone;
    public static readonly string Owner = PhosphorGlyphs.Duotone.CrownSimple;
    public static readonly string OwnershipAuthority = PhosphorGlyphs.Duotone.UserCircleGear;
    public static readonly string ScopeGrant = LembosGlyphs.ScopedBadge.Duotone;
    public static readonly string Delegation = PhosphorGlyphs.Duotone.UserSwitch;

    /// <summary>
    /// The same concepts in the heavier weight, for the relations map.
    /// </summary>
    /// <remarks>
    /// A map node draws its glyph at 22px, where an outline stroke does not read as a shape. Beside a table row the
    /// filled glyph would be louder than its text. Only the concepts the map can draw are here.
    /// </remarks>
    public static class Solid
    {
        public static readonly string BusinessDomain = LembosGlyphs.BusinessDomain.Bold;
        public static readonly string SoftwareSystem = LembosGlyphs.SoftwareSystem.Bold;
        public static readonly string Component = LembosGlyphs.Brick.Bold;
        public static readonly string Api = LembosGlyphs.BallAndSocket.Bold;
        public static readonly string Resource = LembosGlyphs.ManagedStore.Bold;
        public static readonly string Policy = LembosGlyphs.Shield.Bold;
        public static readonly string Blueprint = LembosGlyphs.TemplateSheet.Bold;
        public static readonly string ExecutionTarget = LembosGlyphs.Cluster.Bold;
        public static readonly string Credential = LembosGlyphs.KeyAndSecret.Bold;
        public static readonly string User = LembosGlyphs.Person.Bold;
        public static readonly string Group = LembosGlyphs.OrgChart.Bold;
        public static readonly string Role = LembosGlyphs.KeyBadge.Bold;
        public static readonly string ServiceAccount = LembosGlyphs.Robot.Bold;

        // ── Delivery ──
        // The same glyphs as the outline set above them, in the heavier weight. Paired deliberately: a kind
        // whose two weights are different pictures reads as two kinds when the map and the table are open
        // side by side.
        public static readonly string Environment = LembosGlyphs.PipelineStage.Bold;
        public static readonly string Slot = LembosGlyphs.Rack.Bold;
        public static readonly string InstanceSpec = LembosGlyphs.OrderSheet.Bold;
        public static readonly string WorkloadInstance = LembosGlyphs.Drift.Bold;
        public static readonly string Release = LembosGlyphs.VersionTag.Bold;

        public static readonly string ExecutionTargetRule = LembosGlyphs.FilterFork.Bold;
        public static readonly string AuditLog = LembosGlyphs.Ledger.Bold;
        public static readonly string Artifact = LembosGlyphs.Parcel.Bold;
    }

    /// <summary>
    /// The chrome: the icons that mean an action or a state rather than a domain concept.
    /// </summary>
    public static class Ui
    {
        public static readonly string Search = PhosphorGlyphs.Regular.MagnifyingGlass;

        /// <summary>A detail page whose id names nothing.</summary>
        public static readonly string SearchOff = PhosphorGlyphs.Regular.Binoculars;

        public static readonly string Add = PhosphorGlyphs.Regular.Plus;

        public static readonly string Close = PhosphorGlyphs.Regular.X;


        /// <summary>Opening the navigation drawer on a phone.</summary>
        /// <remarks>
        /// A different picture from <see cref="Menu"/>, because on a phone the drawer opens over the page. It does not
        /// widen from a rail as it does on a desktop.
        /// </remarks>
        public static readonly string Navigation = PhosphorGlyphs.Regular.List;

        public static readonly string Home = LembosGlyphs.Lighthouse.Line;

        public static readonly string Info = PhosphorGlyphs.Regular.Info;

        /// <summary>Retrying a failed request.</summary>
        public static readonly string Refresh = PhosphorGlyphs.Regular.ArrowClockwise;

        /// <summary>Saving work that is not yet published — a draft.</summary>
        public static readonly string Save = PhosphorGlyphs.Regular.FloppyDisk;

        /// <summary>The facets behind a button on a small screen.</summary>
        public static readonly string FilterList = PhosphorGlyphs.Regular.Funnel;

        /// <summary>Following a link out of a card.</summary>
        public static readonly string ArrowForward = PhosphorGlyphs.Regular.ArrowRight;

        /// <summary>Stepping back to the previous question in a builder.</summary>
        public static readonly string ArrowBack = PhosphorGlyphs.Regular.ArrowLeft;

        /// <summary>Scrolling back to the top.</summary>
        public static readonly string ArrowUp = PhosphorGlyphs.Regular.ArrowUp;

        /// <summary>A link that leaves the Portal.</summary>
        public static readonly string OpenInNew = PhosphorGlyphs.Regular.ArrowSquareOut;

        /// <summary>
        /// An application reached in a browser, which a person signs in to. It is not the software the catalogue
        /// describes.
        /// </summary>
        public static readonly string WebApplication = PhosphorGlyphs.Regular.Globe;

        public static readonly string Copy = PhosphorGlyphs.Regular.Copy;

        /// <summary>Saving something as a file — a private key, a document.</summary>
        public static readonly string Download = PhosphorGlyphs.Regular.DownloadSimple;

        public static readonly string Check = PhosphorGlyphs.Regular.Check;

        public static readonly string Warning = PhosphorGlyphs.Regular.Warning;

        /// <summary>The inbox: the bell in the top bar and its page.</summary>
        public static readonly string Notifications = LembosGlyphs.Bell.Line;

        public static readonly string MarkRead = PhosphorGlyphs.Regular.EnvelopeOpen;
        public static readonly string MarkUnread = PhosphorGlyphs.Regular.EnvelopeSimple;

        /// <summary>A group's webhook: the endpoint its notifications go to, and the key that signs them.</summary>
        public static readonly string Webhook = PhosphorGlyphs.Regular.WebhooksLogo;

        public static readonly string Settings = PhosphorGlyphs.Regular.Gear;

        /// <summary>Something waits on a person's decision.</summary>
        public static readonly string AwaitingDecision = PhosphorGlyphs.Regular.UserSound;

        public static readonly string Failed = PhosphorGlyphs.Regular.WarningCircle;

        /// <summary>An entity's audit trail.</summary>
        public static readonly string History = LembosGlyphs.PageBack.Line;

        /// <summary>A subject's work, one row per workflow. Its audit trail is <see cref="History"/>.</summary>
        public static readonly string Activity = LembosGlyphs.Steps.Line;

        /// <summary>A specification read as a document.</summary>
        public static readonly string Description = PhosphorGlyphs.Regular.FileText;

        /// <summary>The values a module is applied with.</summary>
        public static readonly string Inputs = PhosphorGlyphs.Duotone.Code;

        /// <summary>A request that returned nothing.</summary>
        public static readonly string Inbox = PhosphorGlyphs.Regular.Tray;

        /// <summary>Inviting somebody.</summary>
        public static readonly string PersonAdd = PhosphorGlyphs.Regular.UserPlus;

        /// <summary>The signed-in principal.</summary>
        public static readonly string Account = PhosphorGlyphs.Regular.UserCircle;

        public static readonly string ManageAccount = PhosphorGlyphs.Regular.UserGear;

        public static readonly string Logout = PhosphorGlyphs.Regular.SignOut;

        public static readonly string LightMode = PhosphorGlyphs.Regular.Sun;

        public static readonly string DarkMode = PhosphorGlyphs.Regular.Moon;

        /// <summary>Following the operating system's choice rather than a stated one.</summary>
        public static readonly string SystemMode = PhosphorGlyphs.Regular.CircleHalf;

        public static readonly string Link = PhosphorGlyphs.Regular.Link;

        // ── Account management ──
        // Identity's own screens. Here rather than in a set of their own because the two applications are
        // one product to whoever uses them, and a sign-in flow drawn from a different icon set is the first
        // thing that makes it look like a different site.

        public static readonly string Password = PhosphorGlyphs.Regular.Password;

        public static readonly string Passkey = PhosphorGlyphs.Regular.Fingerprint;

        public static readonly string Email = PhosphorGlyphs.Regular.Envelope;

        public static readonly string Lock = PhosphorGlyphs.Regular.Lock;

        /// <summary>An external identity provider connected to the account.</summary>
        public static readonly string Linked = PhosphorGlyphs.Regular.Link;

        public static readonly string Unlink = PhosphorGlyphs.Regular.LinkBreak;

        public static readonly string Edit = PhosphorGlyphs.Regular.PencilSimple;

        public static readonly string Delete = PhosphorGlyphs.Regular.Trash;

        // ── Commands ──

        /// <summary>A detail page's Actions menu where there is no room for its label (a phone).</summary>
        public static readonly string More = PhosphorGlyphs.Regular.DotsThreeVertical;

        public static readonly string Rename = PhosphorGlyphs.Regular.Textbox;

        /// <summary>Taking something out of use without destroying what it recorded.</summary>
        public static readonly string Archive = PhosphorGlyphs.Regular.Archive;

        public static readonly string Restore = PhosphorGlyphs.Regular.ArrowCounterClockwise;

        /// <summary>Re-parenting something in a hierarchy.</summary>
        public static readonly string Move = PhosphorGlyphs.Regular.ArrowsOutCardinal;

        /// <summary>Handing ownership to a different group.</summary>
        public static readonly string ChangeOwner = PhosphorGlyphs.Regular.Swap;

        public static readonly string ChangeType = PhosphorGlyphs.Regular.Tag;

        /// <summary>Starting something that then runs on its own, such as a workflow.</summary>
        public static readonly string Run = PhosphorGlyphs.Regular.Play;

        /// <summary>
        /// A pause: suspending, quarantining or cordoning. Nothing new goes ahead, and what is there stays.
        /// </summary>
        public static readonly string Hold = PhosphorGlyphs.Regular.Pause;

        /// <summary>Draining a slot: what is there has to leave.</summary>
        public static readonly string Drain = LembosGlyphs.RackOut.Line;

        // ── Disclosure and the run log ──

        public static readonly string Expanded = PhosphorGlyphs.Regular.CaretDown;

        public static readonly string Collapsed = PhosphorGlyphs.Regular.CaretRight;

        /// <summary>The previous page of a list, on a phone's pager.</summary>
        public static readonly string PreviousPage = PhosphorGlyphs.Regular.CaretLeft;

        /// <summary>The next page of a list, on a phone's pager.</summary>
        public static readonly string NextPage = PhosphorGlyphs.Regular.CaretRight;

        /// <summary>A pill or a button that opens a menu under it.</summary>
        public static readonly string Dropdown = PhosphorGlyphs.Regular.CaretDown;

        /// <summary>A step's output, read as a terminal would print it.</summary>
        public static readonly string Log = PhosphorGlyphs.Regular.TerminalWindow;

        /// <summary>A step's transcript replayed from where it was stored rather than followed live.</summary>
        public static readonly string Replayed = PhosphorGlyphs.Regular.ArrowCounterClockwise;

        public static readonly string When = PhosphorGlyphs.Regular.CalendarBlank;

        public static readonly string Duration = PhosphorGlyphs.Regular.Timer;

        /// <summary>What a step handed on.</summary>
        public static readonly string Outputs = PhosphorGlyphs.Regular.Export;
    }

    /// <summary>
    /// The type of work a workflow is, shown as a mark on each row of a list. Each type has its own mark, so an update
    /// and a release never look alike in one list.
    /// </summary>
    public static class Work
    {
        /// <summary>A version applied, or a slot built again.</summary>
        public static readonly string Apply = LembosGlyphs.BoxRefresh.Duotone;

        /// <summary>A draft compared with what is deployed, changing nothing.</summary>
        public static readonly string Preview = LembosGlyphs.Eye.Duotone;

        public static readonly string Release = LembosGlyphs.VersionTag.Duotone;

        /// <summary>A slot emptied of what is deployed in it. The slot's drain action shows the same rack.</summary>
        public static readonly string Drain = LembosGlyphs.RackOut.Duotone;

        public static readonly string Teardown = LembosGlyphs.Bin.Duotone;

        public static readonly string Check = LembosGlyphs.CloudCheck.Duotone;

        public static readonly string Inspect = LembosGlyphs.SheetLens.Duotone;

        /// <summary>What is deployed, checked for changes made outside Lembos, changing nothing.</summary>
        public static readonly string DriftCheck = LembosGlyphs.Binoculars.Duotone;

        /// <summary>A preview set beside the update of its version.</summary>
        public static readonly string Compare = LembosGlyphs.PlusMinus.Duotone;
    }

    /// <summary>
    /// A gate on a workflow's graph: a diamond with an arrow through it, as a flow chart draws a gateway. It is drawn
    /// here because Phosphor has no gateway. Its stroke matches Phosphor's regular weight, on MudIcon's 24-unit grid.
    /// </summary>
    public const string Gate =
        "<g fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">"
        + "<polygon points=\"12 3 21 12 12 21 3 12 12 3\"/>"
        + "<line x1=\"8\" y1=\"12\" x2=\"16\" y2=\"12\"/>"
        + "<polyline points=\"13 9 16 12 13 15\"/>"
        + "</g>";

    /// <summary>The status of a workflow, a step, a stage or a release, and what it is waiting for.</summary>
    /// <remarks>
    /// The ends (succeeded, failed, cancelled) are filled, so a finished workflow looks finished at a glance. Anything
    /// still going or held is drawn in outline.
    /// </remarks>
    public static class Progress
    {
        public static readonly string Succeeded = PhosphorGlyphs.Fill.CheckCircle;

        public static readonly string Failed = PhosphorGlyphs.Fill.XCircle;

        /// <summary>Stopped by somebody before it finished.</summary>
        public static readonly string Cancelled = PhosphorGlyphs.Fill.StopCircle;

        /// <summary>Passed over: nothing to do here.</summary>
        public static readonly string Skipped = PhosphorGlyphs.Regular.CircleDashed;

        public static readonly string Running = PhosphorGlyphs.Regular.PlayCircle;

        /// <summary>Free to start, waiting only for somebody to start it.</summary>
        public static readonly string Ready = PhosphorGlyphs.Regular.PlayCircle;

        /// <summary>Started, and waiting on something outside it.</summary>
        public static readonly string Waiting = PhosphorGlyphs.Regular.HourglassHigh;

        /// <summary>In line behind something else.</summary>
        public static readonly string Queued = PhosphorGlyphs.Regular.Hourglass;

        /// <summary>Nothing has happened yet.</summary>
        public static readonly string Pending = PhosphorGlyphs.Regular.Circle;

        public static readonly string AwaitingApproval = PhosphorGlyphs.Regular.UserCheck;

        /// <summary>Refused by a policy until something changes.</summary>
        public static readonly string Blocked = PhosphorGlyphs.Regular.Prohibit;

        /// <summary>Given up on without finishing.</summary>
        public static readonly string Abandoned = PhosphorGlyphs.Regular.MinusCircle;

        /// <summary>Done, and found that what is deployed changed outside Lembos. Drift is not a failure.</summary>
        public static readonly string Drifted = PhosphorGlyphs.Regular.Warning;

        /// <summary>Overtaken by a newer one.</summary>
        public static readonly string Superseded = PhosphorGlyphs.Regular.SkipForward;

        /// <summary>Gone past without being run.</summary>
        public static readonly string Bypassed = PhosphorGlyphs.Regular.FastForward;

        /// <summary>Done in some places and not others.</summary>
        public static readonly string Partial = PhosphorGlyphs.Regular.ListChecks;

        /// <summary>Not started yet, and not yet free to.</summary>
        public static readonly string NotStarted = PhosphorGlyphs.Regular.Clock;

        /// <summary>Held by a freeze: nothing new goes in until it is lifted.</summary>
        public static readonly string Frozen = PhosphorGlyphs.Regular.Snowflake;

        /// <summary>Held by a suspension until it is resumed.</summary>
        public static readonly string Suspended = PhosphorGlyphs.Regular.PauseCircle;

        /// <summary>Starts as soon as the release is triggered.</summary>
        public static readonly string FollowsRelease = PhosphorGlyphs.Regular.ArrowRight;

        /// <summary>Starts when the stage before it finishes.</summary>
        public static readonly string FollowsStage = PhosphorGlyphs.Regular.ArrowBendUpRight;

        /// <summary>Starts only when somebody starts it.</summary>
        public static readonly string StartedByHand = PhosphorGlyphs.Regular.HandTap;

        /// <summary>A person whose approval it asks for.</summary>
        public static readonly string Approver = PhosphorGlyphs.Regular.User;
    }
}
