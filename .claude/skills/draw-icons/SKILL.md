---
name: draw-icons
description: >-
  Choose a Lembos icon or change one: pick the Phosphor glyph for a concept, a Portal module, a type of work or an
  action, compare candidates at every size in light and dark, copy its SVG and constant into PhosphorGlyphs, map it
  in LembosIcons, remove the glyphs it frees, and check it in the running Portal. Use when a new concept or screen
  needs an icon, when an icon reads wrong, when two concepts share a picture, or when asked to "draw", "design" or
  "replace" an icon.
---

# Choose a Lembos icon

The Portal and the Identity Server draw every icon from `LembosIcons`. A screen asks for a concept
(`LembosIcons.Artifact`), never for a picture, so an icon changes in one place.

Every glyph is Phosphor's (`@phosphor-icons/core` 2.1.1, MIT). Lembos once drew its own glyphs for its concepts and
modules: drawn beside Phosphor's they read as a second, rougher set, and the shipwright pictures for the modules
(a workbench, a hull, a rowing crew) read as children's drawings. They were replaced by Phosphor glyphs on
2026-12-01; git history has them. The ship belongs to the logo and to the painted shore under a module's kinds, not to
icons.

## Where things are

| File | What it holds |
|------|---------------|
| `src/Shared/Lembos.Components/Icons/LembosIcons.cs` | Which glyph each concept draws, and in which weight. |
| `src/Shared/Lembos.Components/Icons/PhosphorGlyphs.cs` | The Phosphor glyphs in use, one class per weight. `PhosphorGlyphsTests` holds them to the SVGs under `tests/Portal/Lembos.Portal.Components.Tests/Phosphor/`. |
| `src/Portal/Lembos.Portal.Components/Shared/PageDescriptor.cs` | `PortalModule`: each module's rail icon. |
| `src/Shared/Lembos.Components/Layout/ToneIcon.razor` | The tinted tile a concept icon sits on. Tabs and the navigation rail get the same tile from rules in `Lembos.Components.css` (`.mud-tab .mud-tab-icon-text`, and the mini drawer's `.mud-nav-link-icon`): a pale wash at rest, the full one when selected. A selected rail tile takes the selected tab's primary wash, and its row takes no highlight or bar. A selected kind in a module's list is the selected tab's rounded pill. Never draw a concept as a bare `MudIcon`. |
| `.claude/skills/draw-icons/preview.py` | Draws candidate Phosphor glyphs from the package as a review page and screenshots it. |

## 1. Get the package

The glyphs are not installed anywhere in the repository. Fetch the package into the session's scratchpad, in a
directory of its own, without running its scripts:

```bash
mkdir -p "$SCRATCH/phosphor" && cd "$SCRATCH/phosphor" && npm pack @phosphor-icons/core@2.1.1 --ignore-scripts && tar -xzf phosphor-icons-core-2.1.1.tgz
```

The SVGs are then under `package/assets/<weight>/`, named `name.svg` in `regular` and `name-<weight>.svg` in the
others. Browse the names at phosphoricons.com. Downloading is a file download: ask the user first.

## 2. Pick the picture

- Use the picture the software industry already uses for the idea: a database for a resource, a package for an
  artifact, a robot for a service account, a tag for a release. A concept icon should need no explanation.
- Read the concept's meaning in `docs/domain/<module>/README.md` before choosing. The picture shows what the
  concept *is* in Lembos, not what the word suggests.
- Give a concept its own picture. Two concepts may share one only when they are the same thing at two scopes.
- Make related concepts look related by choosing from one Phosphor family:

  | Family | Glyphs |
  |--------|--------|
  | Modules | `house` (Home), `app-window` (Workspace), `stack` (Platform), `buildings` (Organization) |
  | Principals | `user` (user), `robot` (service account), `users-three` (group) |
  | Access | `identification-badge` (role), `identification-card` (scope grant), `ticket` (permission) |
  | Secrets | `key` (credential), `lock-key` (source access) |
  | Governance | `shield` (policy), `shield-check` (policy rule), `scroll` (audit log) |
  | Artifacts | `package` (artifact), `fingerprint` (provenance), `cloud-arrow-down` (artifact source) |
  | Sheets | `file-code` (blueprint), `clipboard-text` (instance spec) |
  | Targets | `circles-three` (execution target), `funnel` (target rule), `seal-check` (target requirement) |
  | Work | `tag` (release), `arrows-clockwise` (apply), `eye` (preview), `plus-minus` (compare), `binoculars` (drift check), `cloud-check` (connection check), `file-magnifying-glass` (inspect), `sign-out` (drain), `trash` (teardown) |

- A type of work (`LembosIcons.Work`) is shown on a tile in every Activity row beside the others, so the set has to
  read as one family. An action that starts one of them (the slot's Drain, "Check for drift") shows the same mark.

## 3. Look at it

```bash
python3 -I .claude/skills/draw-icons/preview.py "$SCRATCH/phosphor/package/assets" "$SCRATCH/icons.html" --shot "$SCRATCH/icons.png" package fingerprint cloud-arrow-down
```

Name the candidates and their family members, then read the PNG. Each row shows the duotone weight at 96, 48, 24
and 16 pixels, the fill weight on a filled node as the relations map draws it, and the regular weight, in a light
and a dark theme. Check that:

- at 16 pixels it is still the same picture and not a smudge;
- beside its family it looks related, and beside every other glyph it looks different;
- it does not read as something else.

`playwright-cli` refuses `file:` URLs, so the script loads the page as a data URL. Write the HTML and PNG to the
session's scratchpad, not to the repository.

## 4. Map it and clean up

1. Copy each weight you need into `tests/Portal/Lembos.Portal.Components.Tests/Phosphor/<weight>/`, named without
   the weight suffix (`package-duotone.svg` becomes `duotone/package.svg`). The weights are `duotone` for a concept
   beside text and on tiles, `fill` for its `LembosIcons.Solid` entry on the relations map's 22px nodes, and
   `regular` for the chrome (`LembosIcons.Ui`).
2. Run `dotnet test --project tests/Portal/Lembos.Portal.Components.Tests --filter "FullyQualifiedName~PhosphorGlyphsTests"`.
   It prints the constant for each new file: paste it into its class in `PhosphorGlyphs.cs`, in name order.
3. Point the concept at the constant in `LembosIcons.cs`. A module also needs `PortalModule` in `PageDescriptor.cs`.
4. Run the same test again. It names each glyph that no concept uses any more. Delete each from `PhosphorGlyphs.cs`,
   and delete its SVG with `rm`.

## 5. Check it in the Portal

1. `dotnet build Lembos.slnx`, then `dotnet format Lembos.slnx --verify-no-changes`, then
   `dotnet test --project tests/Portal/Lembos.Portal.Components.Tests`.
2. With the platform running, `aspire resource portal rebuild`, then `aspire resource identity rebuild`.
   `Lembos.Components` is shared, so Identity needs the rebuild too.
3. Open a page that shows the icon in the built-in browser and look at it in both themes. The Portal keeps its
   own theme setting (the "Theme:" button in the top bar), so switch it there, and put it back afterwards.
