# Application artwork

AI Dev Companion uses a two-line wordmark and a separate AIC mark. The app and tray use the static
violet key. Installer artwork shows Shift's steel toolbox. The app's violet colours are `#A374FF` and `#6A3FD6`.
Risk colours stay distinct from action colours.

- [Shared banner](../../src/PoolWatch/Assets/companion-banner.png) for the repository README, the setup guide and
  About. Keep its proportions. The app draws a text version in high-contrast mode.
- The Storage Watch upgrade welcome pairs the original [PoolWatch binoculars](poolwatch-emblem-512.png)
  with the AI Dev Companion app icon. It reuses the artwork from the stable release.
- `src/PoolWatch/Assets/poolwatch.ico` supplies the window and taskbar icon in sizes from 16 to 256 px.
  The tray uses the four `tray-*.ico` files. The badges are green for healthy, amber for warning, red for
  critical and grey before the first reading.
- `installer/` holds the six side images at 202 × 386, 269 × 515, 328 × 628, 404 × 772, 431 × 823 and
  539 × 1029 px. Setup picks the closest size for both the side and corner images.
  The corner images are 58, 77, 97 and 124 px square, with transparent margins of 7, 9, 12 and 15 px on
  each edge, respectively. The original corner images are in `installer/` at tag `v1.2.0-beta.1`.
- Windows notifications keep the original beta 1 key artwork in `installer/poolwatch-notification-124x124.png`.
  Setup installs that file as `poolwatch.png`.
- `installer/ready/` holds the Ready page icons at the sizes Setup uses. Their source drawings are in
  [setup-icons](setup-icons/).

## PoolWatch 1.1.2 artwork

The `poolwatch-wordmark-*.png`, `poolwatch-emblem-512.png` and `poolwatch-splash.png` files in this folder
are the PoolWatch binoculars and wordmark used by the stable release. The README illustration and feature icons
in `docs/screenshots/` have light and dark variants. The [PoolWatch 1.1.2 gallery](../POOLWATCH-1.1.2.md) holds
screenshots of the stable interface.
