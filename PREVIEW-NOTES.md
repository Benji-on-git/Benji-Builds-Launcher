# Consolidated local preview

Build using Windows PowerShell: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-Preview.ps1`.
The preview uses a new per-user LocalAppData/BenjiBuilds/Launcher directory. It does not migrate existing installations.
VirCap accepts a trusted extracted standalone package with manifest.json and a verified executable entry point. No actual VirCap package was included in the source archive.
Removal verifies the original installation and retains the complete directory in quarantine. Unexpected or changed files stop removal. Updates validate the new package, quarantine the old version, then install the new one. This is not an atomic update or automatic rollback. Interrupted uninstall requires manual review; installation recovery uses the existing engine. Do not use for production or valuable installations yet. Close applications before updating/removing. No signature checks, downloads, licensing or payments. UI operations are synchronous. Windows compilation and tests are required.
