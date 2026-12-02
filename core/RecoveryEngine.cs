using System;
using System.IO;
using System.Collections.Generic;

namespace BenjiBuilds.Launcher
{
    public class RecoveryInspection
    {
        public string TransactionId { get; set; }
        public string ProductId { get; set; }
        public string JournalStage { get; set; }
        public string LastSuccessfulStage { get; set; }
        public bool RecoveryCommitPrepared { get; set; }

        public bool StagingExists { get; set; }
        public bool FinalExists { get; set; }
        public bool RegistryExists { get; set; }
        public bool MetadataVerified { get; set; }
        public bool OwnershipVerified { get; set; }
        public bool FilesVerified { get; set; }

        public string RecommendedAction { get; set; }
        public string Reason { get; set; }
    }

    public static class RecoveryEngine
    {
        private static RecoveryInspection Decide(
            RecoveryInspection result,
            string action,
            string reason)
        {
            result.RecommendedAction = action;
            result.Reason = reason;

            return result;
        }

        internal static void ValidatePathAncestry(string path)
        {
            string current = Path.GetFullPath(path);

            while (!String.IsNullOrEmpty(current))
            {
                if (Directory.Exists(current) ||
                    File.Exists(current))
                {
                    FileAttributes attributes =
                        File.GetAttributes(current);

                    if ((attributes &
                        FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException(
                            "Reparse point detected: " + current);
                }

                string parent = Path.GetDirectoryName(current);

                if (String.Equals(
                    current,
                    parent,
                    StringComparison.OrdinalIgnoreCase))
                    break;

                current = parent;
            }
        }

        private static bool DirectoryPresent(string path)
        {
            FileAttributes attributes;

            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }

            if ((attributes &
                FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    "Reparse point detected: " + path);

            if ((attributes &
                FileAttributes.Directory) == 0)
                throw new InvalidDataException(
                    "Expected directory but found a file: " + path);

            return true;
        }

        internal static void VerifyInventory(
            string applicationRoot,
            PackageManifest manifest)
        {
            HashSet<string> expectedFiles =
                new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

            HashSet<string> expectedDirectories =
                new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

            string root = Path.GetFullPath(applicationRoot)
                .TrimEnd(Path.DirectorySeparatorChar,
                         Path.AltDirectorySeparatorChar);

            expectedFiles.Add(
                PackageManager.ResolveSafePath(
                    root,
                    InstallationOwnership.MarkerName));

            foreach (PackageFile file in manifest.files)
            {
                string fullPath =
                    PackageManager.ResolveSafePath(
                        root, file.path);

                if (!expectedFiles.Add(fullPath))
                    throw new InvalidDataException(
                        "Duplicate inventory path.");

                string parent =
                    Path.GetDirectoryName(fullPath);

                while (!String.Equals(
                    parent,
                    root,
                    StringComparison.OrdinalIgnoreCase))
                {
                    expectedDirectories.Add(parent);

                    parent = Path.GetDirectoryName(parent);
                }
            }

            Stack<string> directories =
                new Stack<string>();

            directories.Push(root);

            while (directories.Count > 0)
            {
                string directory = directories.Pop();

                foreach (string entry in
                    Directory.GetFileSystemEntries(directory))
                {
                    FileAttributes attributes =
                        File.GetAttributes(entry);

                    if ((attributes &
                        FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException(
                            "Unexpected reparse point: " + entry);

                    if ((attributes &
                        FileAttributes.Directory) != 0)
                    {
                        if (!expectedDirectories.Contains(entry))
                            throw new InvalidDataException(
                                "Unexpected directory: " + entry);

                        directories.Push(entry);
                    }
                    else
                    {
                        if (!expectedFiles.Contains(entry))
                            throw new InvalidDataException(
                                "Unexpected file: " + entry);
                    }
                }
            }
        }

        internal static bool RegistryMatches(
            InstallationRecord registered,
            TransactionRecord transaction,
            PackageManifest manifest,
            string finalPath)
        {
            if (registered == null)
                return false;

            string expectedEntryPoint = null;

            if (!String.IsNullOrWhiteSpace(
                manifest.entryPoint))
            {
                expectedEntryPoint =
                    PackageManager.ResolveSafePath(
                        finalPath,
                        manifest.entryPoint);
            }

            return
                String.Equals(
                    registered.ProductId,
                    transaction.ProductId,
                    StringComparison.Ordinal) &&

                String.Equals(
                    registered.ProductName,
                    manifest.productName,
                    StringComparison.Ordinal) &&

                String.Equals(
                    registered.Version,
                    transaction.ProductVersion,
                    StringComparison.Ordinal) &&

                String.Equals(
                    registered.InstallPath,
                    finalPath,
                    StringComparison.OrdinalIgnoreCase) &&

                String.Equals(
                    registered.EntryPoint,
                    expectedEntryPoint,
                    StringComparison.OrdinalIgnoreCase) &&

                registered.FilesInstalled ==
                    manifest.files.Count;
        }

        public static RecoveryInspection Inspect(
            string managedRoot,
            string registryPath,
            string journalRoot,
            string transactionId)
        {
            using (TransactionLock transactionLock =
                new TransactionLock(managedRoot))
            {
                return InspectInternal(
                    managedRoot,
                    registryPath,
                    journalRoot,
                    transactionId);
            }
        }

        private static RecoveryInspection InspectInternal(
            string managedRoot,
            string registryPath,
            string journalRoot,
            string transactionId)
        {
            RecoveryInspection result =
                new RecoveryInspection();

            result.TransactionId = transactionId;

            try
            {
                ValidatePathAncestry(managedRoot);
                ValidatePathAncestry(registryPath);
                ValidatePathAncestry(journalRoot);

                if (!DirectoryPresent(managedRoot))
                    throw new DirectoryNotFoundException(
                        "Managed application root is missing.");

                Guid parsedId;

                if (!Guid.TryParseExact(
                    transactionId, "N", out parsedId))
                    throw new InvalidDataException(
                        "Invalid transaction ID.");

                string id = parsedId.ToString("N");

                ValidatePathAncestry(
                    Path.Combine(journalRoot, id + ".json"));

                ValidatePathAncestry(
                    Path.Combine(journalRoot, id + ".metadata"));

                TransactionRecord transaction =
                    TransactionJournal.Load(
                        journalRoot, id);

                result.ProductId =
                    transaction.ProductId;

                result.JournalStage =
                    transaction.Stage;

                result.LastSuccessfulStage =
                    transaction.LastSuccessfulStage;

                result.RecoveryCommitPrepared =
                    transaction.RecoveryCommitPrepared;

                // Installation recovery must never interpret
                // another operation as an installation.

                if (!String.Equals(
                    transaction.Operation,
                    "Install",
                    StringComparison.Ordinal))
                    return Decide(
                        result,
                        "ManualReview",
                        "Recovery is not implemented for operation: " +
                        transaction.Operation);


                if (TransactionJournal.IsTerminal(
                    transaction.Stage))
                    return Decide(
                        result,
                        "NoAction",
                        "Transaction has already been resolved.");

                string stagingPath =
                    PackageManager.ResolveSafePath(
                        managedRoot,
                        ".staging-" + id);

                string finalPath =
                    PackageManager.ResolveSafePath(
                        managedRoot,
                        transaction.ProductId);

                result.StagingExists =
                    DirectoryPresent(stagingPath);

                result.FinalExists =
                    DirectoryPresent(finalPath);

                InstallationRecord registered =
                    InstallationRegistry.Find(
                        registryPath,
                        managedRoot,
                        transaction.ProductId);

                result.RegistryExists =
                    registered != null;

                string effectiveStage =
                    transaction.Stage == "RecoveryRequired"
                    ? transaction.LastSuccessfulStage
                    : transaction.Stage;

                if (result.StagingExists &&
                    result.FinalExists)
                    return Decide(
                        result,
                        "ManualReview",
                        "Both staging and final directories exist.");

                if (!result.StagingExists &&
                    !result.FinalExists)
                {
                    if (result.RegistryExists)
                        return Decide(
                            result,
                            "ManualReview",
                            "Registry entry exists without application files.");

                    if (transaction.Stage == "Prepared")
                        return Decide(
                            result,
                            "Cancel",
                            "No installation changes detected.");

                    return Decide(
                        result,
                        "ManualReview",
                        "Application files are missing.");
                }

                if (String.IsNullOrEmpty(effectiveStage))
                    return Decide(
                        result,
                        "ManualReview",
                        "Previous transaction stage is unknown.");

                PackageManifest manifest =
                    TransactionMetadata.Load(
                        journalRoot, id);

                InstallationOwnership.ValidatePackageInventory(
                    manifest);

                result.MetadataVerified = true;

                string applicationRoot =
                    result.FinalExists
                    ? finalPath
                    : stagingPath;

                InstallationOwnership.Validate(
                    applicationRoot,
                    transaction);

                result.OwnershipVerified = true;

                VerifyInventory(
                    applicationRoot,
                    manifest);

                PackageManager.ValidatePackage(
                    applicationRoot,
                    manifest);

                result.FilesVerified = true;

                if (result.StagingExists)
                {
                    if (result.RegistryExists)
                        return Decide(
                            result,
                            "ManualReview",
                            "Registry entry conflicts with staged files.");

                    if (effectiveStage == "Staging" ||
                        effectiveStage == "Verified" ||
                        effectiveStage == "Committing")
                        return Decide(
                            result,
                            "ResumeInstallation",
                            "Complete staged application verified.");

                    return Decide(
                        result,
                        "ManualReview",
                        "Staging directory conflicts with journal stage.");
                }

                // A persisted recovery commit intent permits
                // a verified final directory even when the
                // original failure occurred before Committing.

                bool recoveryCommitAuthorized =
                    transaction.RecoveryCommitPrepared &&
                    (effectiveStage == "Staging" ||
                     effectiveStage == "Verified" ||
                     effectiveStage == "Committing");

                if (!recoveryCommitAuthorized &&
                    effectiveStage != "Committing" &&
                    effectiveStage != "FilesCommitted" &&
                    effectiveStage != "Registered")
                    return Decide(
                        result,
                        "ManualReview",
                        "Final directory conflicts with journal stage.");

                if (!result.RegistryExists)
                    return Decide(
                        result,
                        "CompleteRegistration",
                        "Committed application verified but not registered.");

                if (!RegistryMatches(
                    registered,
                    transaction,
                    manifest,
                    finalPath))
                    return Decide(
                        result,
                        "ManualReview",
                        "Registry information does not match installation.");

                return Decide(
                    result,
                    "FinalizeJournal",
                    "Application and registry verified.");
            }
            catch (Exception error)
            {
                return Decide(
                    result,
                    "ManualReview",
                    error.Message);
            }
        }
    }
}