# Revit MCP plugin UI tokens

**Date:** 2026-12-02 · **Status:** proposal only, not referenced by the plugin project · **Companion spec:** [plugin-ui-spec-2026-12-02.md](../plugin-ui-spec-2026-12-02.md) · **Artboard:** [plugin-ui.html](../artboards/plugin-ui.html)

`PluginTheme.Light.xaml` and `PluginTheme.Dark.xaml` are plain WPF `ResourceDictionary` proposals: `Color`, `SolidColorBrush`, `Thickness`, `CornerRadius`, `Double`, `FontFamily`, and `Style` only. They introduce no third-party dependency and are not linked by `RevitMCPPlugin.csproj`.

## Scheme selection

| Revit versions | Framework | Proposal | Fallback |
| --- | --- | --- | --- |
| 2020-2023 | .NET Framework 4.8 | Merge Light | Light only; never call a newer host API. |
| 2024 | .NET Framework 4.8 | Read host scheme, then merge Light or Dark | Light if detection fails. |
| 2025-2026 | .NET 8 Windows | Read host scheme, then merge Light or Dark | Light if detection fails. |

`UIThemeManager` availability and its exact public API must be verified in Autodesk Revit API documentation before implementation. This audit did not independently verify that contract, so the proposed 2024+ detection is an open implementation question, not an API claim.

## Tier 1: primitives

Raw ARGB values are dictionary-private vocabulary. Controls never reference `Plugin.Color.*`.

| Family | Light values | Dark-only additions |
| --- | --- | --- |
| gray | `#FFF6F8FA`, `#FFEAEFF3`, `#FFB8C2CC`, `#FF667085`, `#FF344054`, `#FF101828` | same palette |
| blue | `#FFEAF3FF`, `#FF0B69D4`, `#FF0759B8` | `#FF84CAFF` |
| green | `#FFECFDF3`, `#FF067647` | `#FF6CE9A6`, `#FF052E1C` |
| amber | `#FFFFFAEB`, `#FFB54708` | `#FFFEC84B`, `#FF2B1D06` |
| red | `#FFFFF1F0`, `#FFB42318` | `#FFFEA3A1`, `#FF3B0A08` |
| surfaces | `#FFFFFFFF` | `#FF101828`, `#FF1D2939`, `#FF0B1220` |

## Tier 2: semantic brushes

| Key | Light | Dark | Job |
| --- | --- | --- | --- |
| `Plugin.Brush.Surface.Canvas` | `#FFFFFFFF` | `#FF101828` | window background |
| `Plugin.Brush.Surface.Raised` | `#FFFFFFFF` | `#FF1D2939` | panel/control |
| `Plugin.Brush.Surface.Sunken` | `#FFF6F8FA` | `#FF0B1220` | inactive/navigation region |
| `Plugin.Brush.Text.Primary` | `#FF101828` | `#FFFFFFFF` | title/body text |
| `Plugin.Brush.Text.Secondary` | `#FF344054` | `#FFB8C2CC` | supporting text |
| `Plugin.Brush.Text.Disabled` | `#FF667085` | `#FF667085` | disabled-only text |
| `Plugin.Brush.Border.Default` | `#FFB8C2CC` | `#FF667085` | resting boundary |
| `Plugin.Brush.Border.Focus` | `#FF0B69D4` | `#FF84CAFF` | focus ring |
| `Plugin.Brush.Action.Primary` | `#FF0759B8` | `#FF0B69D4` | primary action |
| `Plugin.Brush.Action.PrimaryHover` | `#FF0B69D4` | `#FF84CAFF` | action hover |
| `Plugin.Brush.Text.OnAction` | `#FFFFFFFF` | `#FFFFFFFF` | text on action |
| `Plugin.Brush.Status.Connected` / `.Surface` | `#FF067647` / `#FFECFDF3` | `#FF6CE9A6` / `#FF052E1C` | running state |
| `Plugin.Brush.Status.Warning` / `.Surface` | `#FFB54708` / `#FFFFFAEB` | `#FFFEC84B` / `#FF2B1D06` | attention state |
| `Plugin.Brush.Status.Critical` / `.Surface` | `#FFB42318` / `#FFFFF1F0` | `#FFFEA3A1` / `#FF3B0A08` | failure state |

## Tier 3: component resources

| Key | Value | Use |
| --- | --- | --- |
| `Plugin.Font.Family` | Segoe UI | all plugin text |
| `Plugin.Font.Caption` / `.Body` / `.Title` | 12 / 14 / 20 | supporting / normal / title |
| `Plugin.Space.1` to `.5` | 4 / 8 / 12 / 16 / 24 | gaps and insets |
| `Plugin.Radius.Control` / `.Panel` | 4 / 6 | controls/panels |
| `Plugin.Control.Height` / `.Row.Height` | 32 / 40 | minimum controls/list rows |
| `Plugin.Focus.Thickness` | 2 | keyboard focus |
| `Plugin.Button.Primary` / `.Secondary` | semantic resources only | actions |
| `Plugin.Status.Connected` | semantic resources only | status container |

## Contract

1. Merge one dictionary when opening the plugin window; styles use semantic/component keys, never primitives or literal colors.
2. Keep a visible 2px `Plugin.Brush.Border.Focus` focus treatment, logical tab order, and `AutomationProperties.Name` for every non-textual control.
3. At 100%, 150%, and 200% DPI, no status label, command name, or primary action clips. Use WPF device-independent units.
4. Normal text/background pairs must achieve WCAG 2 contrast of at least 4.5:1. Status uses label plus shape plus color.

## Non-goals

- Implementing dictionary merging, host-theme detection, or any existing XAML change.
- Restyling Revit-native ribbon chrome.
- Adding a third-party WPF control library.
