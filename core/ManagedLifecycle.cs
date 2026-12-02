using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;

namespace BenjiBuilds.Launcher
{
    // Conservative MVP: retain quarantined versions, never recursively delete user files.
    public sealed class ManagedLifecycle
    {
        public readonly string Root, Registry, Journals;
        public ManagedLifecycle(string dataRoot)
        {
            dataRoot = Path.GetFullPath(dataRoot);
            Root = Path.Combine(dataRoot, "Applications");
            Registry = Path.Combine(dataRoot, "registry.json");
            Journals = Path.Combine(dataRoot, "Transactions");
            RecoveryEngine.ValidatePathAncestry(dataRoot);
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Journals);
            CheckPaths();
        }
        private void CheckPaths()
        {
            RecoveryEngine.ValidatePathAncestry(Root);
            RecoveryEngine.ValidatePathAncestry(Registry);
            RecoveryEngine.ValidatePathAncestry(Journals);
        }
        private void Ready()
        {
            CheckPaths();
            if (TransactionJournal.GetPending(Journals).Count != 0)
                throw new InvalidOperationException("Pending transactions require recovery.");
        }
        public List<InstallationRecord> Installed()
        {
            using (new TransactionLock(Root)) { CheckPaths(); return InstallationRegistry.GetAll(Registry, Root); }
        }
        private PackageManifest Verify(InstallationRecord record)
        {
            if (record == null) throw new InvalidOperationException("Application is not installed.");
            InstallationRegistry.ValidateManagedInstallPath(Root, record.ProductId, record.InstallPath, true);
            InstallationOwnershipRecord marker = InstallationOwnership.Load(record.InstallPath);
            RecoveryEngine.ValidatePathAncestry(Path.Combine(Journals, marker.TransactionId + ".json"));
            RecoveryEngine.ValidatePathAncestry(Path.Combine(Journals, marker.TransactionId + ".metadata"));
            TransactionRecord original = TransactionJournal.Load(Journals, marker.TransactionId);
            if (original.Operation != "Install" || (original.Stage != "Completed" && original.Stage != "Recovered"))
                throw new InvalidDataException("Original installation is not finalized.");
            PackageManifest manifest = TransactionMetadata.Load(Journals, marker.TransactionId);
            InstallationOwnership.Validate(record.InstallPath, original);
            InstallationOwnership.ValidatePackageInventory(manifest);
            RecoveryEngine.VerifyInventory(record.InstallPath, manifest);
            PackageManager.ValidatePackage(record.InstallPath, manifest);
            if (!RecoveryEngine.RegistryMatches(record, original, manifest, record.InstallPath))
                throw new InvalidDataException("Registry does not match installation.");
            return manifest;
        }
        public void Install(string package, string productId)
        {
            using (new TransactionLock(Root))
            {
                Ready();
                PackageManifest manifest = PackageManager.LoadManifest(package);
                if (manifest.productId != productId) throw new InvalidDataException("Wrong product package.");
                InstallationEngine.InstallTransactional(package, Root, Registry, Journals);
            }
        }
        public string Remove(string productId)
        {
            using (new TransactionLock(Root))
            {
                Ready();
                if (productId == "benji-builds-launcher") throw new InvalidOperationException("Cannot remove launcher.");
                InstallationRecord record = InstallationRegistry.Find(Registry, Root, productId);
                PackageManifest manifest = Verify(record);
                TransactionRecord tx = TransactionJournal.Create(Journals, productId, record.ProductName, record.Version, "Uninstall");
                string quarantine = PackageManager.ResolveSafePath(Root, ".removed-" + tx.TransactionId);
                try
                {
                    TransactionMetadata.Save(Journals, tx.TransactionId, manifest);
                    TransactionJournal.Advance(Journals, tx.TransactionId, "OwnershipVerified", null);
                    TransactionJournal.Advance(Journals, tx.TransactionId, "Quarantining", null);
                    Verify(record);
                    Directory.Move(record.InstallPath, quarantine);
                    TransactionJournal.Advance(Journals, tx.TransactionId, "Quarantined", null);
                    if (!InstallationRegistry.Remove(Registry, Root, productId)) throw new IOException("Registry removal failed.");
                    TransactionJournal.Advance(Journals, tx.TransactionId, "RegistryRemoved", null);
                    TransactionJournal.Advance(Journals, tx.TransactionId, "CleanupPending", null);
                    // Retention is intentional: no destructive cleanup in this preview.
                    TransactionJournal.Advance(Journals, tx.TransactionId, "Completed", null);
                    return quarantine;
                }
                catch (Exception ex)
                {
                    TransactionJournal.Advance(Journals, tx.TransactionId, "RecoveryRequired", ex.Message);
                    throw;
                }
            }
        }
        public string Update(string package, string productId)
        {
            using (new TransactionLock(Root))
            {
                Ready();
                InstallationRecord old = InstallationRegistry.Find(Registry, Root, productId);
                Verify(old);
                PackageManifest next = PackageManager.LoadManifest(package);
                if (next.productId != productId || new Version(next.version) <= new Version(old.Version))
                    throw new InvalidDataException("Select a newer package for this product.");
                PackageManager.ValidatePackage(package, next);
                InstallationOwnership.ValidatePackageInventory(next);
                if (next.installationType != "standalone") throw new InvalidDataException("Unsupported package type.");
                string backup = Remove(productId);
                try { Install(package, productId); }
                catch (Exception ex) { throw new IOException("Update interrupted. Previous version retained at " + backup + ". Use recovery before further operations.", ex); }
                return backup;
            }
        }
        public string Recover()
        {
            using (new TransactionLock(Root))
            {
                CheckPaths();
                List<string> messages = new List<string>();
                foreach (TransactionRecord tx in TransactionJournal.GetPending(Journals))
                {
                    RecoveryExecutionResult result = RecoveryExecutor.Execute(Root, Registry, Journals, tx.TransactionId);
                    messages.Add(tx.ProductId + ": " + result.Outcome + " - " + result.Message);
                }
                return messages.Count == 0 ? "No pending transactions." : String.Join(Environment.NewLine, messages.ToArray());
            }
        }
        public void Launch(string productId)
        {
            using (new TransactionLock(Root))
            {
                Ready();
                InstallationRecord record = InstallationRegistry.Find(Registry, Root, productId);
                Verify(record);
                if (String.IsNullOrEmpty(record.EntryPoint) || !String.Equals(Path.GetExtension(record.EntryPoint), ".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("No executable entry point.");
                Process.Start(new ProcessStartInfo(record.EntryPoint) { WorkingDirectory = record.InstallPath, UseShellExecute = false });
            }
        }
    }
}
