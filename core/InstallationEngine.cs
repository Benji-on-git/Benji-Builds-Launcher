using System;
using System.IO;

namespace BenjiBuilds.Launcher
{
    public class InstallationResult
    {
        public string ProductId { get; set; }
        public string ProductName { get; set; }
        public string Version { get; set; }
        public string InstallPath { get; set; }
        public string EntryPoint { get; set; }
        public DateTime InstalledAtUtc { get; set; }
        public int FilesInstalled { get; set; }
    }

    public static class InstallationEngine
    {
        public static InstallationResult InstallTransactional(
            string packageRoot,
            string installationRoot,
            string registryPath,
            string journalRoot)
        {
            installationRoot =
                Path.GetFullPath(installationRoot);

            Directory.CreateDirectory(installationRoot);

            using (TransactionLock transactionLock =
                new TransactionLock(installationRoot))
            {
                if (TransactionJournal.GetPending(
                    journalRoot).Count > 0)
                    throw new InvalidOperationException(
                        "Pending transactions require recovery.");

                PackageManifest manifest =
                    PackageManager.LoadManifest(packageRoot);

                PackageManager.ValidatePackage(
                    packageRoot, manifest);

                InstallationOwnership.ValidatePackageInventory(
                    manifest);

                if (!String.Equals(
                    manifest.installationType,
                    "standalone",
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Unsupported installation type.");

                string finalPath =
                    PackageManager.ResolveSafePath(
                        installationRoot,
                        manifest.productId);

                if (Directory.Exists(finalPath) ||
                    File.Exists(finalPath))
                    throw new IOException(
                        "Product is already installed or its path exists.");

                if (InstallationRegistry.Find(
                    registryPath,
                    installationRoot,
                    manifest.productId) != null)
                    throw new InvalidOperationException(
                        "Product is already registered.");

                TransactionRecord transaction =
                    TransactionJournal.Create(
                        journalRoot,
                        manifest.productId,
                        manifest.productName,
                        manifest.version);

                string id = transaction.TransactionId;

                string stagingPath =
                    PackageManager.ResolveSafePath(
                        installationRoot,
                        ".staging-" + id);

                try
                {
                    TransactionMetadata.Save(
                        journalRoot,
                        id,
                        manifest);

                    if (Directory.Exists(stagingPath) ||
                        File.Exists(stagingPath))
                        throw new IOException(
                            "Transaction staging path already exists.");

                    transaction =
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "Staging",
                            null);

                    Directory.CreateDirectory(stagingPath);

                    InstallationOwnership.Create(
                        stagingPath,
                        transaction);

                    foreach (PackageFile file in manifest.files)
                    {
                        string source =
                            PackageManager.ResolveSafePath(
                                packageRoot,
                                file.path);

                        string destination =
                            PackageManager.ResolveSafePath(
                                stagingPath,
                                file.path);

                        Directory.CreateDirectory(
                            Path.GetDirectoryName(destination));

                        File.Copy(source, destination, false);
                    }

                    PackageManager.ValidatePackage(
                        stagingPath,
                        manifest);

                    InstallationOwnership.Validate(
                        stagingPath,
                        transaction);

                    transaction =
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "Verified",
                            null);

                    string installedEntryPoint = null;

                    if (!String.IsNullOrWhiteSpace(
                        manifest.entryPoint))
                    {
                        string verifiedEntryPoint =
                            PackageManager.ResolveSafePath(
                                stagingPath,
                                manifest.entryPoint);

                        string relativeEntryPoint =
                            verifiedEntryPoint.Substring(
                                stagingPath.Length + 1);

                        installedEntryPoint =
                            Path.Combine(
                                finalPath,
                                relativeEntryPoint);
                    }

                    InstallationResult result =
                        new InstallationResult
                        {
                            ProductId = manifest.productId,
                            ProductName = manifest.productName,
                            Version = manifest.version,
                            InstallPath = finalPath,
                            EntryPoint = installedEntryPoint,
                            InstalledAtUtc = DateTime.UtcNow,
                            FilesInstalled = manifest.files.Count
                        };

                    transaction =
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "Committing",
                            null);

                    Directory.Move(stagingPath, finalPath);

                    transaction =
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "FilesCommitted",
                            null);

                    InstallationOwnership.Validate(
                        finalPath,
                        transaction);

                    PackageManager.ValidatePackage(
                        finalPath,
                        manifest);

                    InstallationRegistry.Register(
                        registryPath,
                        installationRoot,
                        result);

                    transaction =
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "Registered",
                            null);

                    TransactionJournal.Advance(
                        journalRoot,
                        id,
                        "Completed",
                        null);

                    return result;
                }
                catch (Exception installationError)
                {
                    try
                    {
                        TransactionJournal.Advance(
                            journalRoot,
                            id,
                            "RecoveryRequired",
                            installationError.Message);
                    }
                    catch (Exception journalError)
                    {
                        throw new AggregateException(
                            "Installation failed and journal update failed.",
                            installationError,
                            journalError);
                    }

                    throw;
                }
            }
        }

        public static InstallationResult Install(
            string packageRoot,
            string installationRoot)
        {
            PackageManifest manifest =
                PackageManager.LoadManifest(packageRoot);

            PackageManager.ValidatePackage(
                packageRoot, manifest);

            if (!String.Equals(
                manifest.installationType,
                "standalone",
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Unsupported installation type.");

            installationRoot =
                Path.GetFullPath(installationRoot);

            Directory.CreateDirectory(installationRoot);

            string finalPath =
                PackageManager.ResolveSafePath(
                    installationRoot,
                    manifest.productId);

            if (Directory.Exists(finalPath) ||
                File.Exists(finalPath))
                throw new IOException(
                    "Product is already installed or its path exists.");

            string stagingPath = Path.Combine(
                installationRoot,
                ".staging-" + Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(stagingPath);

            try
            {
                foreach (PackageFile file in manifest.files)
                {
                    string source =
                        PackageManager.ResolveSafePath(
                            packageRoot, file.path);

                    string destination =
                        PackageManager.ResolveSafePath(
                            stagingPath, file.path);

                    Directory.CreateDirectory(
                        Path.GetDirectoryName(destination));

                    File.Copy(source, destination, false);
                }

                PackageManager.ValidatePackage(
                    stagingPath, manifest);

                string installedEntryPoint = null;

                if (!String.IsNullOrWhiteSpace(
                    manifest.entryPoint))
                {
                    string verifiedEntryPoint =
                        PackageManager.ResolveSafePath(
                            stagingPath, manifest.entryPoint);

                    string relativeEntryPoint =
                        verifiedEntryPoint.Substring(
                            stagingPath.Length + 1);

                    installedEntryPoint =
                        Path.Combine(
                            finalPath, relativeEntryPoint);
                }

                InstallationResult result =
                    new InstallationResult
                    {
                        ProductId = manifest.productId,
                        ProductName = manifest.productName,
                        Version = manifest.version,
                        InstallPath = finalPath,
                        EntryPoint = installedEntryPoint,
                        InstalledAtUtc = DateTime.UtcNow,
                        FilesInstalled = manifest.files.Count
                    };

                Directory.Move(stagingPath, finalPath);

                return result;
            }
            catch
            {
                if (Directory.Exists(stagingPath))
                    Directory.Delete(stagingPath, true);

                throw;
            }
        }
    }
}

