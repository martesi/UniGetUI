# UniGetUI Classic: v2026.3.6 backport

Upstream comparison: [v2026.3.4 to v2026.3.6](https://github.com/Devolutions/UniGetUI/compare/v2026.3.4...v2026.3.6).

| Area | Classic change | Upstream |
| --- | --- | --- |
| WinGet | Keep startup catalog timeouts from marking WinGet unhealthy; keep per-user self-elevating installers in the correct account. | [#5788](https://github.com/Devolutions/UniGetUI/pull/5788), [#5891](https://github.com/Devolutions/UniGetUI/pull/5891) |
| Cargo | Verify declared minisign signatures before installing publisher binaries; skip missing crates during update checks. | [#5781](https://github.com/Devolutions/UniGetUI/pull/5781), [#5823](https://github.com/Devolutions/UniGetUI/pull/5823) |
| PowerShell 7 | Retry an AllUsers operation with elevation when a denied write requires it. | [#5786](https://github.com/Devolutions/UniGetUI/pull/5786) |
| Pip | Release the PyPI index from memory when idle; report actionable version lookup failures. | [#5770](https://github.com/Devolutions/UniGetUI/pull/5770), [#5791](https://github.com/Devolutions/UniGetUI/pull/5791) |

Classic already has the Scoop version comparison fix from upstream #5780. WinGet reinstall-on-update stays disabled until Classic can validate the reinstall target and preserve the installed package's identity. The upstream Drivers and More pages require separate WinUI work. Arch AUR and macOS updates are outside Classic's Windows scope.
