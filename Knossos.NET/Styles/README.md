# Futuristic UI

Add `Classes="Futuristic"` to a view root to use Futuristic.axaml, which is included after the Fluent theme. Child views can inherit the styles from their containing view. Shared resource names describe visual roles. `AppStyles.axaml` is kept for reference. Use `Futuristic.axaml` for shared styles and resources.

## Visual language

- Deep blue-black backgrounds use FuturisticBackdrop, a subtle diagonal gradient.
- Panels use FuturisticSurface (#192229), a one-pixel FuturisticBorder (#33424E), and a six-pixel corner radius.
- Text uses FuturisticText (#F3F6FA), with FuturisticMuted (#A9B8C8) for secondary labels. Use the application Inter font: 14px body, 16px supporting text, 30px bold page titles.
- FuturisticAccent (#28ACFF) marks active controls. Selected navigation also uses a leading border and heavier text.
- Use a 4px spacing unit, 12–24px page padding, 12–16px between sections, and at least 44px height for interactive controls.
- Actions use green for Play, amber for Debug, copper for Fred2, blue for settings and primary actions, and red for destructive actions. Always include text labels.
- Reuse Futuristic*Icon vector resources, normally at 20px or 16px in compact navigation.

## Classes

| Element | Classes | Purpose |
| --- | --- | --- |
| Border | surface | Bordered inset panel |
| TextBlock | heading, muted | Page title, secondary text |
| Button | play, debug, editor, accent, danger | Action roles |
| Button | navigation, selected | Sidebar entry and active state |
| Button | `tabHeader`, `selected` | Tab for switching the contents of a shared panel, as in Engines |
| Button | thumbnail | Edge-to-edge media tile |
| TabControl | `tabs` | Tabs for separate panels at any level, as in Develop and Community |

Override the named brush resources to theme the design. Keep component layout in its view; reusable styles belong here. Hover, pressed, and disabled states are defined centrally.

Use 16px medium labels, a 44px minimum target height, and a 2px accent underline on the selected tab. The `tabs` class wraps headers when their row runs out of space. Put `tabHeader` buttons in a `WrapPanel` and bind `Classes.selected` to the active section.

## Responsive layout

Let pages and window content stretch across the available width with 12px of inset spacing. Keep the content aligned with its toolbar or tabs. Use adjacent columns when they have room and stack them at narrow widths. Use a stretching grid row for logs and lists so they grow with the window and can scroll independently of their controls.

Use the selected sidebar entry or window title to identify the view. Add headings for sections, wizard steps, and other content that needs a label.

## Mod Properties

ModPropertiesView owns navigation and internal overlays. Child pages are UserControls; their views and viewmodels live in the corresponding ModProperties folders. Explicit data templates support Android trimming without reflection for these pages.

Use `ModPropertiesViewModel.GetOrCreate` and pass `MenuPageEntry.Information` (the default) for mod details, `MenuPageEntry.Versions` for installing, updating, or modifying a mod, `MenuPageEntry.Options` for Launch Options, or `MenuPageEntry.Files` for Local Files. The overload that accepts a version list preserves the selected installed version and its library card. Launch Options saves changes on navigation, version changes, and closing.

Breakpoints use Avalonia logical pixels. Below 760px the sidebar narrows while retaining icons and labels. Below 940px of content width, description and media stack. Metadata and launch actions wrap; thumbnails adapt to one, two, or three columns. Each page scrolls independently of the sidebar.

Screenshots, reports, and deletion confirmation use an internal overlay. Escape dismisses it, arrow keys navigate screenshots, and focus returns on dismissal. AnimatedImage supports APNG banners and full-size captures. Remote images use the existing cache asynchronously; canceled version requests do not publish stale content. YouTube links are validated and normalized; an explicit preview button opens playback in the platform browser or YouTube app.

Launch buttons are visible only when the resolved FSO build contains the corresponding executable for the current platform. Play in VR and VR Debug use the same Release and Debug executables with the existing VR launch flag. Availability refreshes on version changes and when returning from Launch Options. A manually selected executable retains the default Play action; it has no manifest from which to identify other executable variants.
