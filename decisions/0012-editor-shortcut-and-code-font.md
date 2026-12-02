# 0012: Alt+X runs the highlighted text; Fira Code for code

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

- **Alt+X** (Option+X on macOS) runs the highlighted text, or the whole console when nothing is
  highlighted. Ctrl+Enter no longer runs anything. On macOS the character Option+X would type is
  suppressed.
- Code (editor, result cells, messages) uses **Fira Code** 6.2, bundled in
  `src/DataUi.App/Assets/Fonts` under the SIL Open Font License (`OFL.txt` alongside), so every OS
  renders the same monospace font. Fallbacks: Cascadia Mono, Consolas, Menlo, monospace.

## Consequences

- Fira Code's programming ligatures (for example `!=`, `>=`, `->`) render as ligatures.
- `FontTests` asserts the code font resolves to the bundled Fira Code.
