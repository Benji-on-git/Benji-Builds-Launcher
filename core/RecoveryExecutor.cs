using System;
using System.IO;

namespace BenjiBuilds.Launcher
{
    public class RecoveryExecutionResult
    {
        public string TransactionId { get; set; }
        public string ProductId { get; set; }
        public string Action { get; set; }
        public string Outcome { get; set; }
        public string Message { get; set; }

        public bool Successful { get; set; }
        public bool ChangesMade { get; set; }

        public DateTime CompletedAtUtc { get; set; }
    }

    public static class RecoveryExecutor
    {
        private static RecoveryExecutionResult Finish(
            RecoveryExecutionResult result,
            string outcome,
            string message,
            bool successful)
        {
            result.Outcome = outcome;
            result.Message = message;
            result.Successful = successful;
            result.CompletedAtUtc = DateTime.UtcNow;

            return result;
        }

        public static RecoveryExecutionResult Execute(
            string managedRoot,
            string registryPath,
            string journalRoot,
            string transactionId)
        {
            RecoveryExecutionResult result =
                new RecoveryExecutionResult();

            result.TransactionId = transactionId;
            result.Action = "None";

            using (TransactionLock transactionLock =
                new TransactionLock(managedRoot))
            {
                try
                {
                    // Inspect again while holding the transaction
                    // lock. Never execute an old recommendation.

                    RecoveryInspection inspection =
                        RecoveryEngine.Inspect(
                            managedRoot,
                            registryPath,
                            journalRoot,
                            transactionId);

                    result.ProductId =
                        inspection.ProductId;

                    result.Action =
                        inspection.RecommendedAction;

                    if (result.Action == "NoAction")
                        return Finish(
                            result,
                            "NoAction",
                            inspection.Reason,
                            true);

                    if (result.Action == "ManualReview")
                        return Finish(
                            result,
                            "ManualReview",
                            inspection.Reason,
                            false);

                    if (result.Action == "ResumeInstallation")
                        return Finish(
                            result,
                            "Deferred",
                            "Staging recovery execution is not yet enabled.",
                            false);

                    TransactionRecord transaction =
                        TransactionJournal.Load(
                            journalRoot,
                            transactionId);

                    string effectiveStage =
                        transaction.Stage == "RecoveryRequired"
                        ? transaction.LastSuccessfulStage
                        : transaction.Stage;

                    if (result.Action == "Cancel")
                    {
                        if (transaction.Stage != "Prepared" ||
                            inspection.StagingExists ||
                            inspection.FinalExists ||
                            inspection.RegistryExists)
                            throw new InvalidDataException(
                                "Cancellation conditions are not satisfied.");

                        TransactionJournal.ResolveRecovery(
                            journalRoot,
                            transactionId,
                            "Cancelled",
                            "Prepared installation cancelled. " +
                            "No application changes detected.");

                        result.ChangesMade = true;

                        return Finish(
                            result,
                            "Cancelled",
                            "Unstarted installation safely cancelled.",
                            true);
                    }

                    if (result.Action == "CompleteRegistration")
                    {
                        // A missing registry entry after the journal
                        // recorded Registered is contradictory.
                        // Preserve that state for manual review.

                        if (effectiveStage != "Committing" &&
                            effectiveStage != "FilesCommitted")
                            return Finish(
                                result,
                                "ManualReview",
                                "Registry state conflicts with journal history.",
                                false);

                        if (!inspection.FinalExists ||
                            inspection.StagingExists ||
                            inspection.RegistryExists ||
                            !inspection.MetadataVerified ||
                            !inspection.OwnershipVerified ||
                            !inspection.FilesVerified)
                            throw new InvalidDataException(
                                "Registration conditions are not satisfied.");

                        PackageManifest manifest =
                            TransactionMetadata.Load(
                                journalRoot,
                                transactionId);

                        string finalPath =
                            PackageManager.ResolveSafePath(
                                managedRoot,
                                transaction.ProductId);

                        InstallationOwnership.Validate(
                            finalPath,
                            transaction);

                        PackageManager.ValidatePackage(
                            finalPath,
                            manifest);

                        string entryPoint = null;

                        if (!String.IsNullOrWhiteSpace(
                            manifest.entryPoint))
                        {
                            entryPoint =
                                PackageManager.ResolveSafePath(
                                    finalPath,
                                    manifest.entryPoint);
                        }

                        InstallationResult installation =
                            new InstallationResult
                            {
                                ProductId = transaction.ProductId,
                                ProductName = manifest.productName,
                                Version = transaction.ProductVersion,
                                InstallPath = finalPath,
                                EntryPoint = entryPoint,
                                InstalledAtUtc = DateTime.UtcNow,
                                FilesInstalled = manifest.files.Count
                            };

                        InstallationRegistry.Register(
                            registryPath,
                            managedRoot,
                            installation);

                        result.ChangesMade = true;

                        // If interrupted here, the next inspection
                        // can identify the matching registry entry
                        // and recommend FinalizeJournal.

                        RecoveryInspection verified =
                            RecoveryEngine.Inspect(
                                managedRoot,
                                registryPath,
                                journalRoot,
                                transactionId);

                        if (verified.RecommendedAction !=
                            "FinalizeJournal")
                            return Finish(
                                result,
                                "ManualReview",
                                "Post-registration verification failed: " +
                                verified.Reason,
                                false);

                        TransactionJournal.ResolveRecovery(
                            journalRoot,
                            transactionId,
                            "Recovered",
                            "Verified application registered " +
                            "and recovery completed.");

                        return Finish(
                            result,
                            "Recovered",
                            "Application registration recovered.",
                            true);
                    }

                    if (result.Action == "FinalizeJournal")
                    {
                        if (effectiveStage != "Committing" &&
                            effectiveStage != "FilesCommitted" &&
                            effectiveStage != "Registered")
                            return Finish(
                                result,
                                "ManualReview",
                                "Unexpected journal history.",
                                false);

                        if (!inspection.FinalExists ||
                            inspection.StagingExists ||
                            !inspection.RegistryExists ||
                            !inspection.MetadataVerified ||
                            !inspection.OwnershipVerified ||
                            !inspection.FilesVerified)
                            throw new InvalidDataException(
                                "Journal finalization conditions " +
                                "are not satisfied.");

                        TransactionJournal.ResolveRecovery(
                            journalRoot,
                            transactionId,
                            "Recovered",
                            "Application files and registry " +
                            "verified. Journal finalized.");

                        result.ChangesMade = true;

                        return Finish(
                            result,
                            "Recovered",
                            "Installation journal recovered.",
                            true);
                    }

                    return Finish(
                        result,
                        "ManualReview",
                        "Unsupported recovery action: " +
                        result.Action,
                        false);
                }
                catch (Exception error)
                {
                    // Preserve existing files and records.
                    // Do not attempt destructive rollback.

                    return Finish(
                        result,
                        "Failed",
                        error.Message,
                        false);
                }
            }
        }
    }
}