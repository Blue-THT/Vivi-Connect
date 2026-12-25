# Changelog

## 1.5.0-beta — public release candidate

- Kept the original Vivi Connect name and icon; added the Network Control Center subtitle.
- Moved to .NET 10 LTS (10.0.16 runtime), without changing the prior installed application.
- Separate local settings; read-only migration of previous learned VPN profiles when the new local settings have not yet been created.
- Eight connectivity checks: four critical and four supplementary for Discord and YouTube. Google, Cloudflare and public DNS ping are separate diagnostics; Telegram is not part of ranking.
- Local per-network strategy memory; optional guarded automatic fallback after repeated failures. Full scan remains a user-confirmed operation.
- Retains combined VPN/Zapret mode, learned controls, background virtual desktops, Game Filter/IPSet and YouTube WS.
- Known: FixNet control is experimental and may need manual operation; live strategy timing depends on network; the beta still requires user testing on more Windows builds. No self-updater yet.
