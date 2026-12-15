# v2.1.2

Multiple windows that share the same title (such as multiboxed World of Warcraft clients) now track independent thumbnail positions and settings.

## Fixed

- **Thumbnails moving together for duplicate-title windows.** When multiple monitored clients shared a title (e.g. multiple `Wow` or `World of Warcraft` instances), moving one thumbnail overwrote the shared layout key and snapped all of them to the same spot. Each extra instance now receives a stable slot suffix (`#2`, `#3`, ...) assigned in launch order so layouts, sizes, and exclusions stay independent while dynamic cycling continues to include all instances.
