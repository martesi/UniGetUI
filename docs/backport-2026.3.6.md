# UniGetUI Classic: v2026.3.6 backport

Upstream comparison: [v2026.3.4 to v2026.3.6](https://github.com/Devolutions/UniGetUI/compare/v2026.3.4...v2026.3.6).

| Area | Classic change | Upstream |
| --- | --- | --- |
| WinGet | Keep startup catalog timeouts from marking WinGet unhealthy; keep per-user self-elevating installers in the correct account. | [#5788](https://github.com/Devolutions/UniGetUI/pull/5788), [#5891](https://github.com/Devolutions/UniGetUI/pull/5891) |
| Cargo | Verify declared minisign signatures before installing publisher binaries; skip missing crates during update checks. | [#5781](https://github.com/Devolutions/UniGetUI/pull/5781), [#5823](https://github.com/Devolutions/UniGetUI/pull/5823) |
| PowerShell 7 | Retry an AllUsers operation with elevation when a denied write requires it. | [#5786](https://github.com/Devolutions/UniGetUI/pull/5786) |
| Pip | Release the PyPI index from memory when idle; report actionable version lookup failures. | [#5770](https://github.com/Devolutions/UniGetUI/pull/5770), [#5791](https://github.com/Devolutions/UniGetUI/pull/5791) |

| Windows Drivers | Opt-in Windows Update scan, optional updates, explicit install confirmation, progress and per-driver results. | [#5775](https://github.com/Devolutions/UniGetUI/pull/5775), [#5886](https://github.com/Devolutions/UniGetUI/pull/5886) |
| Git Repositories | Opt-in discovery, manual checks, guarded updates, and branch/worktree inspection and cleanup. | [v2026.3.3](https://github.com/Devolutions/UniGetUI/releases/tag/v2026.3.3) |
| More | Move pages between the sidebar and More; keep tools and update controls together. | [#5820](https://github.com/Devolutions/UniGetUI/pull/5820), [#5854](https://github.com/Devolutions/UniGetUI/pull/5854) |

Classic already has the Scoop version comparison fix from upstream #5780. WinGet reinstall-on-update stays disabled until Classic can validate the reinstall target and preserve the installed package's identity. Classic now implements the Windows Drivers extension, the Git Repositories extension, and the More page in WinUI. Arch AUR, macOS Xcode, and macOS self-update changes are outside Classic's Windows scope.
