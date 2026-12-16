# Alpha update delivery

The previously distributed Alpha 1 deliberately bypassed the update menu for its isolated profile and had no updater helper entry point. The bridge preserves that build and adds the Alpha updater. Apply `alpha1-update-bridge.patch` to the verified Alpha 1 startup-fix source. The original package SHA-256 is `f6e5bef16c0516fabb1bd6c4bf17b1e08ef50c7561e1736788fbe1095510e55c`.

Alpha publishes an exact-format prerelease tag and a SHA-256 manifest for the EXE, ZIPs and sidecar DLLs. Stable and RC retain their release selection rules. The updater is started manually from the standard menu. It requires a dedicated Alpha profile and preserves the same path across restart and future launches from the upgraded directory. Shadow mode cannot apply updates.

The headless test exercised the real two-process replacement and startup protocol. It forced a new process to modify synthetic settings and exit before readiness, then verified the old EXE and settings were restored and the failed version did not loop. The headless child uses a fixture marker and cannot open WinForms. Visual launch and first installation remain Owner acceptance.
