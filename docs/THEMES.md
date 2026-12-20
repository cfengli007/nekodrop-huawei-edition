# Theme packs on the Rust desktop (`.nekotheme` v3)

**3.3.0 GPUI preview:** local and store packs use the same validator. GPUI reads supported palette and layout tokens from v1/v2/v3 manifests. It does not execute XAML or CSS. Use manifest colors for portable themes. The CSS and WebView tools below apply only to the earlier experimental frontend.

Use a single JSON manifest, or a ZIP with `theme.json`, optional `styles.css` and local images in `assets/`. Set `schemaVersion` to 3 for CSS. The desktop reads v1/v2 manifests but does not execute WPF `styles.xaml` or install bundled fonts. Port those styles explicitly. The native tray and drop panels do not render HTML. They consume color and geometry tokens rather than arbitrary CSS.

For WebView text, set `metrics.uiFont` to a system family or to `font://Display.ttf#Display` with `fonts/Display.ttf` inside the pack. The latter is loaded with a document-local CSS font face, never installed into Windows. A missing or unsupported font falls back to the system UI face. Use `chrome.backdrop`, `chrome.corners` and `geometry` for window styling. The OS may disable transparency.

```json
{"schemaVersion":3,"id":"lagoon","name":{"en":"Lagoon","zh":"海湾"},"accent":{"light":"#10776D","dark":"#75D6C7"}}
```

```css
.nd-card { border-radius: 10px; }
.nd-btn-primary:hover { background-color: #10776D; }
```

The validator in [packs.rs](../rust/crates/nekodrop-desktop/src/desktop/packs.rs) accepts selectors made of `.nd-` classes, descendants and listed interaction states. It allows a restricted set of visual declarations. Use `url(nd-theme://assets/example.png)` for local assets. Scripts, external links, imports, unlisted properties and selectors are rejected. Store submission rules are separate from local preview support.

```powershell
nekodrop.exe --validate-theme lagoon.nekotheme
nekodrop.exe --snapshot preview --theme lagoon.nekotheme --lang zh --light
```

## Legacy pack reference (WPF only)

Every theme in nekodrop — **all 9 built-in themes** (`system`, `colourful`, `blue`, `indigo`, `teal`, `rose`, `ink`, `comic`, **`macos`**) and every user-installed theme — runs through the same **Theme Pack v2** engine ([`app/client/Theme.cs`](../app/client/Theme.cs) + [`app/client/ThemeXamlSandbox.cs`](../app/client/ThemeXamlSandbox.cs)).

## Installing a theme

1. **Drag and drop**:
   - Drag any `.nekotheme` file (single JSON or ZIP theme pack) into **Settings → General** — nekodrop validates, installs, and applies it immediately.
   - Or drag it onto the **main panel** or **Finder window** background — nekodrop prompts to confirm before installing. (Dropping onto a peer device still sends the file normally.)
2. **From the store**: **Settings → Store → Themes** lists the themes of the official store with a preview; **Install** downloads the `.nekotheme`, checks its SHA-256 against the signed list and installs it for the current user (no administrator rights); installed themes show **Use**.
3. **Import & manage**:
   - Use **Import theme…** and **Themes folder** (`%LocalAppData%\nekodrop\themes\`) in **Settings → General**, or right-click / click **Remove theme** on any custom swatch.

## What a `.nekotheme` pack can customize

A `.nekotheme` file can be either a **single UTF-8 JSON file** (<= 256 KB) or a **ZIP archive renamed to `.nekotheme`** (<= 16 MB):

```
my-theme.nekotheme (ZIP)
├── theme.json            # Manifest: colors, light/dark modes, chrome, geometry, art slots
├── styles.xaml           # Optional sandboxed WPF ResourceDictionary overriding ANY control or menu
├── assets/               # Optional PNG/JPG/WEBP/GIF/BMP/ICO art (backgrounds, logos, hub, device icons)
└── fonts/                # Optional .ttf / .otf fonts
```

- **Window chrome (`chrome`)**: `titleBar` (`"windows"` | `"macos"` traffic lights), `backdrop` (`"mica"` | `"acrylic"` frosted blur | `"tabbed"` | `"solid"`), `corners` (`"round"` | `"roundSmall"` | `"square"`).
- **Parametric geometry (`geometry`)**: corner radii (`cardRadius`, `buttonRadius`, `dialogRadius`, `popupRadius`, `inputRadius`, `segmentRadius`, `menuItemRadius`) and paddings/borders.
- **Custom art slots (`art`) & image brushes**: replace the brand mark, radar hub icon, per-device icons (`phone`, `tablet`, `laptop`, `desktop`, `default`), window background, and radar artwork via `asset://...`.
- **Sandboxed `styles.xaml`**: override any control or menu style (`WinCard`, `WinButton`, `WinPrimary`, `WinToggle`, `Pivot`, `Segment`, `SegmentBox`, `ModeCard`, `WinTextBox`, `WinCombo`, `WinContextMenu`, `WinMenuItem`, `TrayMenuPanel`, `TrayMenuItem`, `AskBubble`, `ScrollBar`, `MacTrafficDot`). A strict XML AST whitelist blocks XAML RCE gadgets, external URIs, DTDs, and arbitrary CLR namespaces.

## Sharing a theme in the store

Send a pull request to [`nekodrop-store`](https://github.com/zheznanohana/nekodrop-store) adding `themes/<id>/`:

- `<id>.nekotheme` — the id must be the one in its `theme.json`, not a built-in id, and `theme.json` needs an `author`;
- `preview.png` (or `.jpg` / `.webp`, at most 2 MB) — shown on the store card.

Run `nekodrop.exe --validate-theme <id>.nekotheme` before sending it. The store accepts only `theme.json`, `styles.xaml`, images in `assets/` and `.ttf` / `.otf` in `fonts/` — no scripts or programs. After the maintainer merges it, the store's CI lists it in the signed `index.json`.

在 [`nekodrop-store`](https://github.com/zheznanohana/nekodrop-store) 提 PR，新增 `themes/<id>/`：`<id>.nekotheme`（id 与 `theme.json` 一致、不能和内置主题重名，`theme.json` 要写 `author`）和一张 `preview.png`（或 `.jpg` / `.webp`，不超过 2 MB）。提交前先跑 `nekodrop.exe --validate-theme <id>.nekotheme`。包里只能有 `theme.json`、`styles.xaml`、`assets/` 里的图片和 `fonts/` 里的字体，不能带脚本或程序。维护者合并后会出现在「设置 → 商店 → 主题」里。

## Authoring with AI or CLI

Invoke the repo's **`create-theme`** skill (`.agents/skills/create-theme/SKILL.md`), check the full token & template guide in [`.agents/skills/create-theme/references/token-reference.md`](../.agents/skills/create-theme/references/token-reference.md), or inspect the built-in reference packs in [`app/client/Themes/`](../app/client/Themes/) (especially `macos.nekotheme` + `macos.styles.xaml`).

```powershell
# Validate JSON/ZIP structure, assets, XAML sandbox, and all 70+ tokens (light + dark)
nekodrop.exe --validate-theme .\my-theme.nekotheme

# Render off-screen PNG snapshots of all 35 UI states with your theme
nekodrop.exe --snapshot .\preview --theme .\my-theme.nekotheme --lang zh
```
