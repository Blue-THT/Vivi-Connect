# Test report — 1.5.0-beta

Candidate built with Microsoft .NET SDK 10.0.405 and self-contained .NET 10.0.16 runtime, Windows x64. Release compile: 0 warnings, 0 errors.

## Verified on Windows 11 24H2

- Portable EXE --selftest: exit 0. Covers blank configuration, legacy migration and original profile preservation, saved-profile reload in a child process, backup recovery, selector rules, rating, local history, auto-fallback guards and tuning fixtures.
- Portable EXE --selftest-selector: exit 0.
- Portable EXE --selftest-learning: exit 0 using a synthetic VPN window.
- Portable EXE --selftest-desktops: initial run exit 6; detailed framework-dependent rerun exit 0, repeated portable run exit 0. The successful test confirmed the current desktop remained unchanged during simulated connect/disconnect and window moves. This is intentionally a beta; behavior on other builds can differ.
- Portable EXE --smoketest-ui: exit 0; screenshots contain synthetic states and example paths, no actual user settings or connection details.
- Predecessor archives retained (SHA-256 unchanged). Real VPN was not disconnected; only fixture windows and test files used.

## Not verified

- A completely fresh Windows 10 or Windows 11 VM, other DPI settings or every virtual-desktop build.
- Live end-to-end BAT scan, reconnect latency, real failover, actual FixNet switching, every third-party VPN UI, or combined filter compatibility on every network.
- Antivirus reputation / signing. This candidate is unsigned.
- GitHub publication and release feedback: pending. MIT approved by the project owner.