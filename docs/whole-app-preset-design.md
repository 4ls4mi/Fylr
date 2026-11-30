# Whole-app preset design contract

## Status

The owner selected the first whole-app design direction, Aurora, for the release. Aurora is implemented alongside Mint Line, Graphite Spectrum and Graphite Mint in the Appearance settings gallery. It applies a coordinated palette and material to shared Fylr resources, sidebar, buttons, typography, menus, Control Panel, Recycle Bin, Settings and Fylr-hosted pickers. Aurora preserves the user’s existing folder artwork and partition-meter styles. Existing advanced sidebar/button/text controls remain available; changing one marks the active whole-app preset as customized.

## Scope

A chosen whole-app preset must style every Fylr-owned interface consistently:

- Home, drives, grid/list/details views, file and folder tiles, both side panels, recent activity and search.
- Control Panel categories and Fylr-hosted applets, Recycle Bin, and Settings.
- Hosted Open/Save pickers, properties, confirmations, progress, update and font windows.
- Title bars and tabs, navigation, address/search fields and their attached actions.
- All command buttons, menus, submenus, dropdowns, sliders, toggles, trees, tooltips and status messages.

This scope covers Fylr's own components. Windows-owned or third-party dialogs which cannot be hosted retain their originating interface and validation.

## Proposed directions

| Design | Material and lighting | Selection treatment |
| --- | --- | --- |
| Aurora | Cool slate surfaces, clear mint accents, soft rounded controls, smaller file and folder rows | Quiet slate selection with a precise mint edge; retains existing folder artwork and partition meters |
| Mint Line | Fine-grain charcoal, mint line icons, ice-blue secondary artwork, narrow local neon emission | Thin leading rail in navigation; mint rim on hover; restrained dark pressed fill |
| Graphite Spectrum | Graphite, crisp cyan/ice illumination, representative multicolor navigation icons | Colored lower-edge selection; cyan button outlines; distinct semantic accents |
| Graphite Mint | Satin graphite, mint/cyan/lavender icon palette, softly rounded geometry | Fine illuminated rim and subtle interior tint; less intense steady glow |

The approved image is the visual target for geometry, icon treatment, typography, material, spacing, and every interaction state. Matching a few accent colors does not fulfill the design.

## Shared behavior

- One preset selection resolves material, geometry, spacing, icon family, text roles and interaction states together. Aurora preserves existing folder artwork and partition-meter appearance.
- Preserve independent sidebar customization and advanced overrides. Applying an override marks the appearance as customized; preset defaults can be restored.
- Window controls retain amber minimize, mint maximize/restore and coral close states.
- Function windows use representative icons: Control Panel, Recycle Bin, Settings, and pickers each have their own identity.
- Folder tiles use the folder silhouette as the whole tile, with name and size inside. Custom folder artwork follows the same silhouette. Files with application logos use the logo itself, rather than placing it inside another generic tile. Unknown types have a full file-shaped fallback with the extension.
- Copy path and Paste path remain adjacent to the address field. Compact partition information must not obscure the address or displace the folder view.
- Main and picker address bars expose clickable breadcrumbs, a locations menu and recent-path menu. Picker layouts keep Ctrl/Shift multi-selection and an empty-space context menu.
- Every interactive control has legible idle, hover, pressed, selected, keyboard-focus and disabled states. Destructive commands keep a distinct meaning.
- Local outlines and bounded shadows provide light and depth. Avoid broad haze over labels, opaque hover floods, and diffuse text glow that reduces readability.
- Keep sound controls and test sound available independently of theme selection. Keep native validation, cancellation, overwrite confirmation and recovery behavior intact.

## Implementation and acceptance

Use a shared resolved theme definition consumed by all real components. Replace hardcoded menu/picker surfaces, button geometry, and mixed icon rendering where necessary; do not simulate a new preset only in its preview.

Preview samples should render the same components as the application. After implementation, compare native Windows captures of the file view, Control Panel, Recycle Bin, Settings, picker, menus and dialogs against the approved image. Include hover/pressed/focus states, narrow windows and larger font/layout scale. Label scaled fixtures separately from native OS-DPI verification.

Keep navigation responsive: reuse frozen geometries/brushes, cache any fine grain, keep steady glow static, use short state transitions, respect reduced motion, and avoid a timer or expensive live blur for every tile/control.
