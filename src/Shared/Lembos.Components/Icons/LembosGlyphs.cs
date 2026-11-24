namespace Lembos.Components.Icons;

/// <summary>The glyphs drawn for Lembos itself, on MudIcon's 24px grid.</summary>
/// <remarks>
/// Named after the picture, as <see cref="PhosphorGlyphs"/> is. <see cref="LembosIcons"/> says which concept each one
/// draws, so two concepts can share a picture and a concept can change picture in one edit there.
/// <para>
/// Each glyph is one shape layer and one line layer, and every weight is made from the same two. A concept's glyph
/// in a table and on the relations map is then the same picture by construction rather than by care. The lines are
/// 1.5 units, the width of Phosphor's regular and duotone weights, so a drawn glyph and a Phosphor glyph sit side by
/// side without one looking heavier. Everything is drawn in <c>currentColor</c>, so the theme colours it.
/// </para>
/// </remarks>
internal static class LembosGlyphs
{
    // ── Rail ──

    public static readonly Glyph Lighthouse = new(
        """<path d="M9.6 9H14.4L15.4 20.5H8.6Z"/><path d="M8 6.6L3.8 5V9.6L8 8Z"/><path d="M16 6.6L20.2 5V9.6L16 8Z"/>""",
        """<path d="M9.6 9L8.6 20.5M14.4 9L15.4 20.5M9.2 14.5H14.8M5.5 20.5H18.5"/><rect x="9.5" y="6" width="5" height="3" rx="0.5"/><path d="M9 6L12 3.5L15 6"/><path d="M7.5 6.4L4 5.2M7.5 8.2L4 9.4M16.5 6.4L20 5.2M16.5 8.2L20 9.4"/>""");

    public static readonly Glyph Workbench = new(
        """<rect x="3" y="11" width="18" height="2" rx="0.5"/><rect x="5" y="7" width="5" height="4" rx="0.8"/>""",
        """<rect x="3" y="11" width="18" height="2" rx="0.5"/><rect x="5" y="7" width="5" height="4" rx="0.8"/><path d="M10 9.4L18.5 10.3M6.5 13L4.5 20M6.5 13L8.5 20M17.5 13L15.5 20M17.5 13L19.5 20"/>""");

    public static readonly Glyph HullFrame = new(
        """<path d="M4.6 6.4L20 4.5Q21.5 9.5 19.5 13.6Q12 18.5 4.5 13.4Q3 10 4.6 6.4Z"/>""",
        """<path d="M4.5 13.4Q12 18.5 19.5 13.6M19.5 13.6Q21.5 9.5 20 4.5M4.5 13.4Q3 10 4.6 6.4"/><path d="M8 15.5Q6.8 11.5 7.6 7.5M11.5 16.1Q10.6 12 11.2 7.2M15 15.9Q14.3 11.8 15 7"/><path d="M2.5 21L21.5 18.5M8 15.5V20.3M16 15.8V19.2"/>""");

    public static readonly Glyph Crew = new(
        """<path d="M3 12.5H21Q20 16.8 15.5 16.8H8Q4 16.8 3 12.5Z"/>""",
        """<path d="M3 12.5H21Q20 16.8 15.5 16.8H8Q4 16.8 3 12.5Z"/><path d="M3 12.5Q2 8.5 4.2 6.8Q5.6 5.8 6 7.2"/><path d="M21 12.5Q22 10.2 21.2 8.6"/><circle cx="8.5" cy="7.4" r="1.2"/><circle cx="13" cy="7.4" r="1.2"/><circle cx="17.5" cy="7.4" r="1.2"/><path d="M7.3 12.5V10.6Q7.3 9.5 8.5 9.5Q9.7 9.5 9.7 10.6V12.5M11.8 12.5V10.6Q11.8 9.5 13 9.5Q14.2 9.5 14.2 10.6V12.5M16.3 12.5V10.6Q16.3 9.5 17.5 9.5Q18.7 9.5 18.7 10.6V12.5"/><path d="M8.5 16.8L6.5 20.5M13 16.8L11 20.5M17.5 16.6L15.5 20.5"/>""");

    // ── Catalog ──

    public static readonly Glyph BusinessDomain = new(
        """<path d="M13.5 4.5C15.5 5.4 16.5 4 18.5 5.5C21 7.5 20.5 11 19.5 13.5C18.5 16 20 18 17.5 19.5C15.5 17 11.5 15 13 13C15 10.5 11.5 8 13.5 4.5Z"/>""",
        """<path d="M4 8C5 4.5 10 3 13.5 4.5C15.5 5.4 16.5 4 18.5 5.5C21 7.5 20.5 11 19.5 13.5C18.5 16 20 18 17.5 19.5C14.5 21.3 9 20.5 6.5 18.5C3.5 16 2.8 11.5 4 8Z"/><path d="M13.5 4.5C11.5 8 15 10.5 13 13C11.5 15 15.5 17 17.5 19.5"/>""");

    public static readonly Glyph SoftwareSystem = new(
        """<rect x="10" y="5.5" width="4" height="4" rx="0.6"/><circle cx="7.5" cy="16" r="2"/><rect x="14.5" y="14" width="4" height="4" rx="0.6"/>""",
        """<rect x="3" y="3" width="18" height="18" rx="3" stroke-dasharray="2 2.2"/><rect x="10" y="5.5" width="4" height="4" rx="0.6"/><circle cx="7.5" cy="16" r="2"/><rect x="14.5" y="14" width="4" height="4" rx="0.6"/><path d="M12 9.5V11.8M7.5 11.8H16.5M7.5 11.8V14M16.5 11.8V14"/>""");

    public static readonly Glyph Brick = new(
        """<rect x="3" y="10" width="18" height="9" rx="1.5"/>""",
        """<rect x="3" y="10" width="18" height="9" rx="1.5"/><rect x="5.5" y="6.5" width="4.5" height="3.5" rx="0.8"/><rect x="14" y="6.5" width="4.5" height="3.5" rx="0.8"/>""");

    public static readonly Glyph BallAndSocket = new(
        """<circle cx="13.5" cy="12" r="2.8"/>""",
        """<path d="M14.5 7.1A5 5 0 1 0 14.5 16.9M3 12H8.1"/><circle cx="13.5" cy="12" r="2.8"/><path d="M16.3 12H21"/>""");

    public static readonly Glyph ManagedStore = new(
        """<path d="M3.5 7V17A5.5 2.5 0 0 0 14.5 17V7Z"/>""",
        """<ellipse cx="9" cy="7" rx="5.5" ry="2.5"/><path d="M3.5 7V17A5.5 2.5 0 0 0 14.5 17V7M3.5 12A5.5 2.5 0 0 0 14.5 12"/><path d="M16.6 8.6H19.8A1.7 1.7 0 0 0 20 5.2A2.3 2.3 0 0 0 15.8 5.8A1.4 1.4 0 0 0 16.6 8.6Z"/>""");

    // ── Delivery ──

    public static readonly Glyph VersionTag = new(
        """<path d="M2.5 8H11.5L15.5 12L11.5 16H2.5Z"/>""",
        """<path d="M2.5 8H11.5L15.5 12L11.5 16H2.5Z"/><circle cx="6" cy="12" r="1.1"/><path d="M17 12H21.5M19.2 9.7L21.5 12L19.2 14.3"/>""");

    public static readonly Glyph PipelineStage = new(
        """<rect x="8" y="7.5" width="8" height="9" rx="2"/>""",
        """<path d="M2 12H8M16 12H22M5 9.5V14.5M19 9.5V14.5"/><rect x="8" y="7.5" width="8" height="9" rx="2"/>""");

    public static readonly Glyph Rack = new(
        """<rect x="10" y="8.5" width="4" height="7" rx="0.8"/>""",
        """<rect x="2.5" y="6.5" width="19" height="11" rx="2"/><rect x="4.5" y="8.5" width="4" height="7" rx="0.8"/><rect x="10" y="8.5" width="4" height="7" rx="0.8"/><rect x="15.5" y="8.5" width="4" height="7" rx="0.8"/><path d="M11.3 10.7H12.7M11.3 12H12.7M11.3 13.3H12.7"/>""");

    public static readonly Glyph OrderSheet = new(
        """<path d="M14.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H18A1.5 1.5 0 0 0 19.5 19.5V8Z"/>""",
        """<path d="M14.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H18A1.5 1.5 0 0 0 19.5 19.5V8ZM14.5 3V8H19.5"/><path d="M9.5 5.3L11.8 6.4L9.5 7.5L7.2 6.4ZM7.2 6.4V8.9L9.5 10L11.8 8.9V6.4M9.5 7.5V10"/><rect x="7.5" y="12.5" width="2.2" height="2.2" rx="0.4"/><rect x="7.5" y="16.3" width="2.2" height="2.2" rx="0.4"/><path d="M12 13.6H16.5M12 17.4H16.5"/>""");

    public static readonly Glyph Drift = new(
        """<rect x="3.5" y="8.5" width="12" height="12" rx="2"/>""",
        """<rect x="3.5" y="8.5" width="12" height="12" rx="2"/><path d="M8.5 8.5V5.5A2 2 0 0 1 10.5 3.5H18.5A2 2 0 0 1 20.5 5.5V13.5A2 2 0 0 1 18.5 15.5H15.5" stroke-dasharray="2 2"/>""");

    public static readonly Glyph DashedTarget = new(
        """<rect x="4" y="4" width="16" height="16" rx="3"/>""",
        """<rect x="4" y="4" width="16" height="16" rx="3" stroke-dasharray="2 2.2"/><path d="M8.6 12.2L10.9 14.5L15.4 10"/>""");

    public static readonly Glyph Route = new(
        """<path d="M17.5 3.5L21.5 5.2L17.5 7Z"/>""",
        """<path d="M4.5 18.5C8 18.5 8 14.5 11 14.5C14 14.5 14.5 10.5 17.5 10.5" stroke-dasharray="0.1 2.4"/><circle cx="4.5" cy="18.5" r="1.5"/><circle cx="11" cy="14.5" r="1.5"/><path d="M17.5 10.5V3.5L21.5 5.2L17.5 7"/>""");

    // ── Infrastructure ──

    public static readonly Glyph TemplateSheet = new(
        """<path d="M14.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H18A1.5 1.5 0 0 0 19.5 19.5V8Z"/>""",
        """<path d="M14.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H18A1.5 1.5 0 0 0 19.5 19.5V8ZM14.5 3V8H19.5"/><path d="M12 10.5L15 12L12 13.5L9 12ZM9 12V15.5L12 17L15 15.5V12M12 13.5V17"/>""");

    public static readonly Glyph Cluster = new(
        """<path d="M12 3.6L14.94 5.3V8.7L12 10.4L9.06 8.7V5.3Z"/>""",
        """<path d="M12 3.6L14.94 5.3V8.7L12 10.4L9.06 8.7V5.3Z"/><path d="M7.5 11.6L10.44 13.3V16.7L7.5 18.4L4.56 16.7V13.3Z"/><path d="M16.5 11.6L19.44 13.3V16.7L16.5 18.4L13.56 16.7V13.3Z"/><path d="M10.5 9.6L9 11.9M13.5 9.6L15 11.9M10.44 15H13.56"/>""");

    public static readonly Glyph HexCheck = new(
        """<path d="M12 3.5L19.36 7.75V16.25L12 20.5L4.64 16.25V7.75Z"/>""",
        """<path d="M12 3.5L19.36 7.75V16.25L12 20.5L4.64 16.25V7.75Z"/><path d="M8.6 12.2L10.9 14.5L15.4 10"/>""");

    public static readonly Glyph Parcel = new(
        """<path d="M4 7L12 11V20.5L4 16.5Z"/>""",
        """<path d="M12 3L20 7L12 11L4 7Z"/><path d="M4 7V16.5L12 20.5L20 16.5V7M12 11V20.5"/><path d="M8 5L16 9V12"/>""");

    public static readonly Glyph ParcelHistory = new(
        """<path d="M2.5 5.4L8.5 8.3V15.1L2.5 12.2Z"/>""",
        """<path d="M8.5 2.5L14.5 5.4L8.5 8.3L2.5 5.4Z"/><path d="M2.5 5.4V12.2L8.5 15.1L14.5 12.2V5.4M8.5 8.3V15.1"/><path d="M5.5 3.9L11.5 6.8V9"/><path d="M19.96 14.5A4 4 0 1 0 18.5 19.96M17.6 22L18.5 19.96L16.3 19.6"/>""");

    public static readonly Glyph ParcelSource = new(
        """<path d="M2.5 5.4L8.5 8.3V15.1L2.5 12.2Z"/>""",
        """<path d="M8.5 2.5L14.5 5.4L8.5 8.3L2.5 5.4Z"/><path d="M2.5 5.4V12.2L8.5 15.1L14.5 12.2V5.4M8.5 8.3V15.1"/><path d="M5.5 3.9L11.5 6.8V9"/><rect x="11.55" y="16.5" width="6.5" height="3.4" rx="1.7" transform="rotate(-45 14.8 18.2)"/><rect x="14.95" y="13.1" width="6.5" height="3.4" rx="1.7" transform="rotate(-45 18.2 14.8)"/>""");

    public static readonly Glyph Wrench = new(
        """<path d="M13.2 10.8L4.8 19.2"/>""",
        """<path d="M19.6 6.6A4.2 4.2 0 0 1 13.9 11.7L6.3 19.3A1.8 1.8 0 0 1 3.7 16.7L11.3 9.1A4.2 4.2 0 0 1 16.4 3.4L14 5.8L14.6 8.4L17.2 9Z"/>""");

    public static readonly Glyph KeyAndSecret = new(
        """<circle cx="7" cy="9" r="3.5"/>""",
        """<circle cx="7" cy="9" r="3.5"/><path d="M10.5 9H20M17.5 9V11.5M20 9V11"/><path d="M7 15.6V18.8M5.6 16.4L8.4 18M5.6 18L8.4 16.4M12 15.6V18.8M10.6 16.4L13.4 18M10.6 18L13.4 16.4M17 15.6V18.8M15.6 16.4L18.4 18M15.6 18L18.4 16.4"/>""");

    public static readonly Glyph SourceKey = new(
        """<circle cx="7" cy="8" r="3.2"/>""",
        """<circle cx="7" cy="8" r="3.2"/><path d="M10.2 8H19.5M17.2 8V10.3M19.5 8V10"/><path d="M8 14.5L5.5 17L8 19.5M16 14.5L18.5 17L16 19.5M13 14L11 20"/>""");

    // ── Governance ──

    public static readonly Glyph FilterFork = new(
        """<path d="M4.5 7.5L10 10.8H12.5V13.2H10L4.5 16.5Z"/>""",
        """<path d="M4.5 7.5L10 10.8H12.5V13.2H10L4.5 16.5Z"/><path d="M12.5 12C16 12 16 6.5 20 6.5M12.5 12C16 12 16 17.5 20 17.5M18 4.8L20 6.5L18 8.2M18 15.8L20 17.5L18 19.2"/>""");

    public static readonly Glyph Shield = new(
        """<path d="M12 3L19.5 5.5V11C19.5 16 16 19.5 12 21C8 19.5 4.5 16 4.5 11V5.5Z"/>""",
        """<path d="M12 3L19.5 5.5V11C19.5 16 16 19.5 12 21C8 19.5 4.5 16 4.5 11V5.5Z"/><path d="M8.8 12L11 14.2L15.4 9.8"/>""");

    public static readonly Glyph ShieldRule = new(
        """<path d="M12 3L19.5 5.5V11C19.5 16 16 19.5 12 21C8 19.5 4.5 16 4.5 11V5.5Z"/>""",
        """<path d="M12 3L19.5 5.5V11C19.5 16 16 19.5 12 21C8 19.5 4.5 16 4.5 11V5.5Z"/><path d="M8.8 10.5H15.2M8.8 13.5H13"/>""");

    public static readonly Glyph Ledger = new(
        """<rect x="3.5" y="3" width="12" height="17" rx="1.5"/>""",
        """<path d="M15.5 11V4.5A1.5 1.5 0 0 0 14 3H5A1.5 1.5 0 0 0 3.5 4.5V18.5A1.5 1.5 0 0 0 5 20H11.5"/><path d="M6.5 7H12.5M6.5 10.5H12.5M6.5 14H9.5"/><circle cx="16.5" cy="16.5" r="4.5"/><path d="M16.5 14.2V16.5L18 17.6"/>""");

    public static readonly Glyph PageBack = new(
        """<rect x="4.5" y="3" width="10.5" height="18" rx="1.5"/>""",
        """<path d="M15 9V4.5A1.5 1.5 0 0 0 13.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H11"/><path d="M7.5 7H12M7.5 10.5H11M7.5 14H10"/><path d="M19.96 13.5A4 4 0 1 0 18.5 18.96M17.6 21L18.5 18.96L16.3 18.6"/>""");

    // ── Organization ──

    public static readonly Glyph OrgChart = new(
        """<circle cx="12" cy="5" r="2"/><path d="M8.8 10.2Q8.8 7.8 12 7.8Q15.2 7.8 15.2 10.2Z"/>""",
        """<circle cx="12" cy="5" r="2"/><path d="M8.8 10.2Q8.8 7.8 12 7.8Q15.2 7.8 15.2 10.2Z"/><path d="M12 10.2V12.3M6.5 12.3H17.5M6.5 12.3V14M17.5 12.3V14"/><circle cx="6.5" cy="15.9" r="1.8"/><circle cx="17.5" cy="15.9" r="1.8"/><path d="M3.5 21Q3.5 18.6 6.5 18.6Q9.5 18.6 9.5 21M14.5 21Q14.5 18.6 17.5 18.6Q20.5 18.6 20.5 21"/>""");

    public static readonly Glyph Person = new(
        """<circle cx="12" cy="8" r="4"/><path d="M4.5 20.5C4.5 16 8 13.8 12 13.8S19.5 16 19.5 20.5Z"/>""",
        """<circle cx="12" cy="8" r="4"/><path d="M4.5 20.5C4.5 16 8 13.8 12 13.8S19.5 16 19.5 20.5Z"/>""");

    public static readonly Glyph Robot = new(
        """<rect x="6.5" y="5" width="11" height="8.5" rx="2.5"/>""",
        """<rect x="6.5" y="5" width="11" height="8.5" rx="2.5"/><path d="M12 5V3.2M5 8.2V10.4M19 8.2V10.4"/><circle cx="9.8" cy="9" r="1.1"/><circle cx="14.2" cy="9" r="1.1"/><path d="M10.5 11.6H13.5"/><path d="M4.5 21C4.5 17.4 7.8 15.5 12 15.5S19.5 17.4 19.5 21"/>""");

    public static readonly Glyph KeyBadge = new(
        """<rect x="5" y="5" width="14" height="16" rx="2"/>""",
        """<rect x="5" y="5" width="14" height="16" rx="2"/><path d="M10 5V3H14V5"/><circle cx="9.5" cy="13" r="2"/><path d="M11.5 13H16M14.5 13V14.8M16 13V14.3"/>""");

    public static readonly Glyph Ticket = new(
        """<path d="M3 7H21V10A2 2 0 0 0 21 14V17H3V14A2 2 0 0 0 3 10Z"/>""",
        """<path d="M3 7H21V10A2 2 0 0 0 21 14V17H3V14A2 2 0 0 0 3 10Z"/><path d="M15.5 7.8V8.8M15.5 11.4V12.6M15.5 15.2V16.2M7 12L8.8 13.8L12 10.5"/>""");

    public static readonly Glyph ScopedBadge = new(
        """<rect x="8" y="7.5" width="8" height="10" rx="1.5"/>""",
        """<path d="M3 7V4.5A1.5 1.5 0 0 1 4.5 3H7M17 3H19.5A1.5 1.5 0 0 1 21 4.5V7M21 17V19.5A1.5 1.5 0 0 1 19.5 21H17M7 21H4.5A1.5 1.5 0 0 1 3 19.5V17"/><rect x="8" y="7.5" width="8" height="10" rx="1.5"/><path d="M10.5 7.5V6.3H13.5V7.5"/><circle cx="10.8" cy="12.8" r="1.2"/><path d="M12 12.8H14.6M13.8 12.8V13.9"/>""");

    // ── Work ──

    public static readonly Glyph Steps = new(
        """<circle cx="18.8" cy="12" r="2.8"/>""",
        """<circle cx="4.5" cy="12" r="2"/><circle cx="11" cy="12" r="2"/><circle cx="18.8" cy="12" r="2.8"/><path d="M6.5 12H9M13 12H16M18.1 10.8L20 12L18.1 13.2Z"/>""");

    public static readonly Glyph Bell = new(
        """<path d="M6 16.5V11A6 6 0 0 1 18 11V16.5L19.5 18H4.5Z"/>""",
        """<path d="M6 16.5V11A6 6 0 0 1 18 11V16.5L19.5 18H4.5Z"/><path d="M10 20.5A2 2 0 0 0 14 20.5M12 5V3.5"/>""");

    public static readonly Glyph Linked = new(
        """<rect x="2.5" y="11" width="7" height="7" rx="1.5"/>""",
        """<rect x="2.5" y="11" width="7" height="7" rx="1.5"/><rect x="14.5" y="11" width="7" height="7" rx="1.5"/><path d="M6 9C6 4.5 18 4.5 18 9M16.2 7.3L18 9L19.8 7.3"/>""");

    public static readonly Glyph BoxRefresh = new(
        """<rect x="8.5" y="8.5" width="7" height="7" rx="1.2"/>""",
        """<rect x="8.5" y="8.5" width="7" height="7" rx="1.2"/><path d="M8 18.93A8 8 0 1 1 16 18.93M18.26 19.24L16 18.93L16.86 16.82"/>""");

    public static readonly Glyph Eye = new(
        """<path d="M2.5 12C5 7 9 5.5 12 5.5S19 7 21.5 12C19 17 15 18.5 12 18.5S5 17 2.5 12Z"/>""",
        """<path d="M2.5 12C5 7 9 5.5 12 5.5S19 7 21.5 12C19 17 15 18.5 12 18.5S5 17 2.5 12Z"/><circle cx="12" cy="12" r="3"/>""");

    public static readonly Glyph Binoculars = new(
        """<circle cx="7" cy="15.5" r="4"/><circle cx="17" cy="15.5" r="4"/>""",
        """<circle cx="7" cy="15.5" r="4"/><circle cx="17" cy="15.5" r="4"/><path d="M4 12.8L5.5 5.5H8.5L10 12.8M14 12.8L15.5 5.5H18.5L20 12.8M10.4 14H13.6"/>""");

    public static readonly Glyph PlusMinus = new(
        """<rect x="3.5" y="3.5" width="17" height="17" rx="3"/>""",
        """<rect x="3.5" y="3.5" width="17" height="17" rx="3"/><path d="M12 6.5V11.5M9.5 9H14.5M9.5 15.5H14.5"/>""");

    public static readonly Glyph Bin = new(
        """<path d="M6 6.5L7 20H17L18 6.5Z"/>""",
        """<path d="M4 6.5H20M9.5 6.5V4.5H14.5V6.5M6 6.5L7 20H17L18 6.5M10 10V16.5M14 10V16.5"/>""");

    public static readonly Glyph RackOut = new(
        """<rect x="2.5" y="7" width="12" height="10" rx="2"/>""",
        """<rect x="2.5" y="7" width="12" height="10" rx="2"/><rect x="4.5" y="9" width="3.5" height="6" rx="0.7"/><rect x="9" y="9" width="3.5" height="6" rx="0.7"/><path d="M14.5 12H21M18.5 9.5L21 12L18.5 14.5"/>""");

    public static readonly Glyph CloudCheck = new(
        """<path d="M7 18.5H17.5A4 4 0 0 0 18 10.5A6 6 0 0 0 6.6 9.6A4.5 4.5 0 0 0 7 18.5Z"/>""",
        """<path d="M7 18.5H17.5A4 4 0 0 0 18 10.5A6 6 0 0 0 6.6 9.6A4.5 4.5 0 0 0 7 18.5Z"/><path d="M9.5 14L11.3 15.8L14.8 12.3"/>""");

    public static readonly Glyph SheetLens = new(
        """<rect x="4.5" y="3" width="10.5" height="18" rx="1.5"/>""",
        """<path d="M15 9V4.5A1.5 1.5 0 0 0 13.5 3H6A1.5 1.5 0 0 0 4.5 4.5V19.5A1.5 1.5 0 0 0 6 21H11"/><path d="M7.5 7H12M7.5 10.5H11"/><circle cx="16" cy="15" r="3.8"/><path d="M18.8 17.8L21 20"/>""");
}

/// <summary>A glyph as its two layers: the shape the duotone tints, and the lines drawn over it.</summary>
internal sealed record Glyph(string Shape, string Lines)
{
    private const string Pen = "fill=\"none\" stroke=\"currentColor\" stroke-linecap=\"round\" stroke-linejoin=\"round\"";

    /// <summary>The concepts' weight, beside text: the shape tinted under the lines.</summary>
    public string Duotone => $"""<g fill="currentColor" opacity="0.2">{Shape}</g><g {Pen} stroke-width="1.5">{Lines}</g>""";

    /// <summary>The relations map's weight, where a node draws at 22px and a thin line does not read as a shape.</summary>
    public string Bold => $"""<g fill="currentColor" opacity="0.45">{Shape}</g><g {Pen} stroke-width="2">{Lines}</g>""";

    /// <summary>The chrome's weight: lines only, as Phosphor's regular glyphs are.</summary>
    public string Line => $"""<g {Pen} stroke-width="1.5">{Lines}</g>""";

    /// <summary>
    /// A module's emblem: the shape filled solid and the lines thickened, so it still reads as a silhouette when
    /// drawn faint.
    /// </summary>
    public string Silhouette => $"""<g fill="currentColor" opacity="0.4">{Shape}</g><g {Pen} stroke-width="1.8">{Lines}</g>""";
}
