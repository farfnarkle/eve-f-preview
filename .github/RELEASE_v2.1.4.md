# v2.1.4

Reserve screen space for edge-docked thumbnails so maximized and snapped apps automatically fill the rest of the monitor, and clean up system-name labels on non-EVE thumbnails.

## Added

- **Reserve screen space for thumbnails.** New opt-in toggle under **Thumbnails → Layout** that uses Windows' AppBar API to reserve the monitor edge strip occupied by your thumbnails. Maximizing or snapping other apps (like Discord) fills the remaining screen space right up to your thumbnails, dynamically expanding or collapsing as thumbnail columns change.

## Fixed

- **Hide `[unknown]` system label on non-EVE thumbnails.** When "Show system name on thumbnail" is enabled, non-EVE apps and games no longer display `[unknown]` under their title.
