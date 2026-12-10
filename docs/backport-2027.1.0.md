# UniGetUI Classic: 2027.1.0 backport

[Upstream release] · [Changes since 2026.3.6]

| Area | Classic behavior |
| --- | --- |
| Microsoft Store | Opt-in source, package details and prices, install and update. |
| uv | Python tool manager and WinUI interpreter selection. Pinned tools stay pinned. |
| Sidebar | Right-click to show or hide pages. Hidden pages move to More. |
| Blocked updates | Show locking programs. Offer confirmed graceful close or retry after restart. |
| Bundles | Keep local sources and full IDs. Order install scripts. Restore skipped versions. |
| Drivers | Show the installed version for unplugged devices when Windows reports it. |
| Manager Health | Select and copy an expanded manager report as one block. |
| Package managers | Port Windows fixes for WinGet, Chocolatey, PowerShell, vcpkg, Git, npm, Cargo, pip, and Pinget. |
| Details and lists | Improve description and release-note wrapping. Dispatch package-state changes on the UI thread. |

## Classic boundaries

- Windows and WinUI only. Keep the Classic installation and update identity.
- Store prices appear in package details. Discover keeps its current columns and sort order.
- Windows Smart App Control fix requires a trusted installer signer. The Classic release remains unsigned.
- The Devolutions Agent and managed catalog changes do not apply to Classic.
- Classic already supports installing from a package page opened by the command line.

[Upstream release]: https://github.com/Devolutions/UniGetUI/releases/tag/v2027.1.0
[Changes since 2026.3.6]: https://github.com/Devolutions/UniGetUI/compare/v2026.3.6...v2027.1.0
