---
name: draw-icons
description: >-
  Draw a Lembos icon or change one: pick the picture for a concept or a Portal module, draw it as an SVG glyph in
  LembosGlyphs on the 24-unit grid, preview it at every size in light and dark, map it in LembosIcons, remove the
  Phosphor glyphs it frees, and check it in the running Portal. Use when a new concept or screen needs an icon, when
  an icon reads wrong, when two concepts share a picture, or when asked to "draw", "design" or "replace" an icon.
---

# Draw a Lembos icon

The Portal and the Identity Server draw every icon from `LembosIcons`. A screen asks for a concept
(`LembosIcons.Artifact`), never for a picture, so an icon changes in one place.

## Where things are

| File | What it holds |
|------|---------------|
| `src/Shared/Lembos.Components/Icons/LembosGlyphs.cs` | The glyphs drawn for Lembos. Each one is a `Glyph(Shape, Lines)`, named after the picture (`Parcel`, `Robot`). |
| `src/Shared/Lembos.Components/Icons/LembosIcons.cs` | Which glyph each concept draws, and in which weight. |
| `src/Shared/Lembos.Components/Icons/PhosphorGlyphs.cs` | Glyphs copied from Phosphor 2.1.1. `PhosphorGlyphsTests` holds them to the SVGs under `tests/Portal/Lembos.Portal.Components.Tests/Phosphor/`. |
| `src/Portal/Lembos.Portal.Components/Shared/PageDescriptor.cs` | `PortalModule`: each module's rail icon and emblem. |
| `src/Shared/Lembos.Components/Layout/ToneIcon.razor` | The tinted tile a concept icon sits on. Tabs and the navigation rail get the same tile from rules in `Lembos.Components.css` (`.mud-tab .mud-tab-icon-text`, and the mini drawer's `.mud-nav-link-icon`): a pale wash at rest, the full one when selected. A selected rail tile takes the selected tab's primary wash, and its row takes no highlight or bar. A selected kind in a module's list is the selected tab's rounded pill. Never draw a concept as a bare `MudIcon`. |
| `.claude/skills/draw-icons/preview.py` | Draws glyphs from `LembosGlyphs.cs` as a review page and screenshots it. |

## 1. Decide what is drawn and what comes from Phosphor

- **A concept** (a thing the platform holds: an artifact, a role, a policy rule) is drawn in `LembosGlyphs`.
- **A Portal module** (Workspace, Platform, Organization) is a place, not a thing. It is drawn from Greek
  shipbuilding, where the name Lembos comes from: workbench, hull frame, rowing crew. Home is a lighthouse.
- **A type of work** (`LembosIcons.Work`: apply, preview, release, drift check…) is drawn too. Each one is a kind
  of workflow Lembos runs, shown on a tile in every Activity row beside the others, so the set has to be one family.
  An action that starts one of them (the slot's Drain, "Check for drift") shows the same mark.
- **An action, a state or a vendor** stays on Phosphor or on `LembosBrands`: add, close, arrows, edit, delete,
  succeeded, waiting, the webhook logo. People already know those pictures.

## 2. Pick the picture

- Use the picture the software industry already uses for the idea: a database for a resource, a package box for
  an artifact, a robot for a service account, a version tag for a release. A concept icon should need no
  explanation. Save the nautical pictures for the modules.
- Read the concept's meaning in `docs/domain/<module>/README.md` before choosing. The picture shows what the
  concept *is* in Lembos, not what the word suggests.
- Give a concept its own picture. Two concepts may share one only when they are the same thing at two scopes.
- Make related concepts look related, by drawing a variant of an existing glyph:

  | Family | Glyphs |
  |--------|--------|
  | Principals | `Person` (user), `Robot` (service account), `OrgChart` (group) |
  | Access | `KeyBadge` (role), `ScopedBadge` (scope grant), `Ticket` (permission) |
  | Secrets | `KeyAndSecret` (credential), `SourceKey` (source access) |
  | Governance | `Shield` (policy), `ShieldRule` (policy rule) |
  | Artifacts | `Parcel` (artifact), `ParcelHistory` (provenance), `ParcelSource` (artifact source) |
  | Sheets | `TemplateSheet` (blueprint), `OrderSheet` (instance spec), `Ledger` (audit log), `PageBack` (history) |
  | State | `Drift` (instance: desired against observed), `DashedTarget` (desired state) |
  | Targets | `Cluster` (execution target), `HexCheck` (execution target requirement) |
  | Work | `VersionTag` (release), `BoxRefresh` (apply), `Eye` (preview), `PlusMinus` (compare), `Binoculars` (drift check), `CloudCheck` (connection check), `SheetLens` (inspect), `RackOut` (drain), `Bin` (teardown) |

- When the user wants to compare ideas first, a raster concept sheet is quicker than drawing. The Figma MCP's
  `generate_image` makes one, but **each call spends the user's Figma AI credits: ask first**. Put several
  candidates in one image, each labelled, on near-black, each on a rounded tile tinted in its colour at about 15%,
  drawn with 1.5px rounded strokes plus the same colour at 30% as fill. Never ship the raster. It only chooses the
  picture.

## 3. Draw the glyph

Add a `Glyph` to `LembosGlyphs.cs`, under the section banner that fits, named after the picture.

- **Grid**: a 24-unit `viewBox`. Keep everything between 2 and 22, and the main shape between 3 and 21.
- **`Shape`**: the one region the duotone tints, usually the main body. Shapes only: `path`, `rect`, `circle`,
  `ellipse`.
- **`Lines`**: the complete drawing, outlines included. The lines are drawn 1.5 units wide with round caps and
  joins, which is Phosphor's width, so the two families sit side by side.
- **No colours and no stroke or fill attributes**: the `Glyph` record supplies `currentColor`, the widths and the
  opacities. The only attributes allowed on an element are its geometry, `stroke-dasharray` and `transform`.
- **No text**, and no detail smaller than about 1.5 units: it disappears at 16 pixels.
- **Nothing hidden behind something else.** No layer is opaque, so a line under a shape shows through. Stop the
  line where the other shape starts. `Ledger` stops its sheet's edges where the clock begins.
- Dashes read at `stroke-dasharray="2 2.2"`. A dotted line is `"0.1 2.4"` with the round caps.

A glyph has four weights, all made from the same two layers. That keeps a concept the same picture everywhere:

| Weight | Where | In `LembosIcons` |
|--------|-------|------------------|
| `Duotone` | beside text, on tiles | the concept fields |
| `Bold` | the relations map's 22px nodes | `LembosIcons.Solid` |
| `Line` | chrome that Phosphor's regular weight surrounds (Home, Activity, History, Notifications) | `LembosIcons.Ui` |
| `Silhouette` | a module's emblem, drawn at 10% under its kinds | `LembosIcons.Emblem` |

## 4. Look at it

```bash
python3 -I .claude/skills/draw-icons/preview.py /path/in/scratchpad/glyphs.html --shot /path/in/scratchpad/glyphs.png Parcel ParcelHistory
```

Name the new glyph and its family members, then read the PNG. Each row shows 96, 48, 24 and 16 pixels, the bold
weight on a filled node, and the silhouette at full and at 10%, in a light and a dark theme. Check that:

- at 16 pixels it is still the same picture and not a smudge;
- beside its family it looks related, and beside every other glyph it looks different;
- it does not read as something else. Earlier drafts read as a fried egg, handcuffs, a mug, a comb and a face;
- the weight matches its neighbours: no thicker lines and no larger area of tint.

`playwright-cli` refuses `file:` URLs, so the script loads the page as a data URL. Write the HTML and PNG to the
session's scratchpad, not to the repository.

## 5. Map it and clean up

1. Point the concept at the glyph in `LembosIcons.cs`: `.Duotone` for the concept, `.Bold` for its `Solid` entry
   when it has one. A module also needs `PortalModule` in `PageDescriptor.cs`.
2. Run `dotnet test --project tests/Portal/Lembos.Portal.Components.Tests --filter "FullyQualifiedName~PhosphorGlyphsTests"`.
   It names each Phosphor glyph that no concept uses any more. Delete each from `PhosphorGlyphs.cs`, and delete its
   SVG under `tests/Portal/Lembos.Portal.Components.Tests/Phosphor/<weight>/` with `rm`.
3. To add a Phosphor glyph instead, drop the SVG from `@phosphor-icons/core` 2.1.1 into that folder and run the same
   test. It prints the constant to paste.

## 6. Check it in the Portal

1. `dotnet build Lembos.slnx`, then `dotnet format Lembos.slnx --verify-no-changes`, then
   `dotnet test --project tests/Portal/Lembos.Portal.Components.Tests`.
2. With the platform running, `aspire resource portal rebuild`, then `aspire resource identity rebuild`.
   `Lembos.Components` is shared, so Identity needs the rebuild too.
3. Open a page that shows the icon in the built-in browser and look at it in both themes. The Portal keeps its
   own theme setting (the "Theme:" button in the top bar), so switch it there, and put it back afterwards.

Concepts declared in `LembosIcons` that still draw a Phosphor glyph have no screen yet. Draw each one when its first
screen arrives, with this skill.
