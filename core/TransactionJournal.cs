using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public class TransactionRecord
    {
        public int JournalVersion { get; set; }
        public string TransactionId { get; set; }
        public string Operation { get; set; }
        public string ProductId { get; set; }
        public string ProductName { get; set; }
        public string ProductVersion { get; set; }
        public string Stage { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public string LastError { get; set; }
        public string RecoveryDetails { get; set; }
        public string LastSuccessfulStage { get; set; }
        public DateTime? FailedAtUtc { get; set; }
        public bool RecoveryCommitPrepared { get; set; }
        public DateTime? RecoveryCommitPreparedAtUtc { get; set; }
    }

    public static class TransactionJournal
    {
        private static DateTime GetJournalUtcNow()
        {
            DateTime now = DateTime.UtcNow;

            long ticks = now.Ticks -
                (now.Ticks % TimeSpan.TicksPerMillisecond);

            return new DateTime(ticks, DateTimeKind.Utc);
        }

        public static bool IsTerminal(string stage)
        {
            return stage == "Completed" ||
                   stage == "Recovered" ||
                   stage == "RolledBack" ||
                   stage == "Cancelled";
        }

        private static bool IsRecoveryCommitStage(string stage)
        {
            return stage == "Staging" ||
                   stage == "Verified" ||
                   stage == "Committing";
        }

        // Caller must hold the managed installation transaction
        // lock and verify staged files before recording intent.

        public static TransactionRecord PrepareRecoveryCommit(
            string journalRoot,
            string transactionId)
        {
            TransactionRecord record =
                Load(journalRoot, transactionId);

            if (IsTerminal(record.Stage))
                throw new InvalidOperationException(
                    "Resolved transactions cannot prepare recovery.");

            string effectiveStage =
                record.Stage == "RecoveryRequired"
                ? record.LastSuccessfulStage
                : record.Stage;

            if (!IsRecoveryCommitStage(effectiveStage))
                throw new InvalidOperationException(
                    "Transaction stage does not permit recovery commit.");

            // Idempotent: preserve the first recovery intent
            // timestamp and avoid unnecessary journal writes.

            if (record.RecoveryCommitPrepared)
                return record;

            DateTime now = GetJournalUtcNow();

            record.RecoveryCommitPrepared = true;
            record.RecoveryCommitPreparedAtUtc = now;
            record.UpdatedAtUtc = now;

            // Preserve original stage and failure history.
            // No application files are modified here.

            Save(journalRoot, record, false);

            return record;
        }

        public static TransactionRecord ResolveRecovery(
            string journalRoot,
            string transactionId,
            string outcome,
            string recoveryDetails)
        {
            TransactionRecord record =
                Load(journalRoot, transactionId);

            if (IsTerminal(record.Stage))
                throw new InvalidOperationException(
                    "Transaction has already been resolved.");

            if (outcome != "Recovered" &&
                outcome != "RolledBack" &&
                outcome != "Cancelled")
                throw new InvalidOperationException(
                    "Invalid recovery outcome.");

            if (String.IsNullOrWhiteSpace(recoveryDetails))
                throw new ArgumentException(
                    "Recovery details are required.");

            if (outcome == "Cancelled" &&
                record.Stage != "Prepared")
                throw new InvalidOperationException(
                    "Only prepared transactions can be cancelled.");

            if (outcome == "Recovered" &&
                record.Stage == "Prepared")
                throw new InvalidOperationException(
                    "Prepared transaction cannot be recovered as installed.");

            record.Stage = outcome;

            record.RecoveryDetails = recoveryDetails;

            record.UpdatedAtUtc = GetJournalUtcNow();

            Save(journalRoot, record, false);

            return record;
        }

        private static readonly HashSet<string> ValidStages =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "Prepared",
                "Staging",
                "Verified",
                "Committing",
                "FilesCommitted",
                "Registered",
                "Completed",
                "Recovered",
                "RolledBack",
                "Cancelled",
                "RecoveryRequired"
            };

        private static string GetJournalPath(
            string journalRoot,
            string transactionId)
        {
            Guid id;

            if (!Guid.TryParseExact(
                transactionId, "N", out id))
                throw new InvalidDataException(
                    "Invalid transaction ID.");

            return Path.Combine(
                Path.GetFullPath(journalRoot),
                id.ToString("N") + ".json");
        }

        private static void Validate(
            TransactionRecord record)
        {
            if (record == null)
                throw new InvalidDataException(
                    "Transaction record is missing.");

            if (record.JournalVersion != 1)
                throw new InvalidDataException(
                    "Unsupported journal version.");

            Guid id;

            if (!Guid.TryParseExact(
                record.TransactionId, "N", out id))
                throw new InvalidDataException(
                    "Invalid transaction ID.");

            if (!String.Equals(
                record.Operation,
                "Install",
                StringComparison.Ordinal))
                throw new InvalidDataException(
                    "Unsupported transaction operation.");

            if (String.IsNullOrWhiteSpace(record.ProductId) ||
                !System.Text.RegularExpressions.Regex.IsMatch(
                    record.ProductId,
                    @"\A[a-z0-9][a-z0-9-]{0,63}\z"))
                throw new InvalidDataException(
                    "Invalid product ID.");

            if (String.IsNullOrWhiteSpace(record.ProductName))
                throw new InvalidDataException(
                    "Product name is required.");

            Version version;

            if (!Version.TryParse(
                record.ProductVersion, out version))
                throw new InvalidDataException(
                    "Invalid product version.");

            if (!ValidStages.Contains(record.Stage))
                throw new InvalidDataException(
                    "Invalid transaction stage.");

            if (record.RecoveryCommitPrepared !=
                record.RecoveryCommitPreparedAtUtc.HasValue)
                throw new InvalidDataException(
                    "Recovery commit intent timestamp mismatch.");

            if (record.RecoveryCommitPrepared)
            {
                string intentStage =
                    record.Stage == "RecoveryRequired"
                    ? record.LastSuccessfulStage
                    : record.Stage;

                if (!IsTerminal(record.Stage) &&
                    !IsRecoveryCommitStage(intentStage))
                    throw new InvalidDataException(
                        "Recovery commit intent conflicts with journal stage.");

                if (record.Stage == "Prepared" ||
                    record.Stage == "Cancelled" ||
                    record.Stage == "Completed")
                    throw new InvalidDataException(
                        "Invalid recovery commit intent state.");
            }

            if (record.LastSuccessfulStage != null)
            {
                string stage = record.LastSuccessfulStage;

                if (stage != "Prepared" &&
                    stage != "Staging" &&
                    stage != "Verified" &&
                    stage != "Committing" &&
                    stage != "FilesCommitted" &&
                    stage != "Registered" &&
                    stage != "Completed")
                    throw new InvalidDataException(
                        "Invalid last successful transaction stage.");

                if (!IsTerminal(record.Stage) &&
                    record.Stage != "RecoveryRequired" &&
                    record.Stage != stage)
                    throw new InvalidDataException(
                        "Transaction stage history mismatch.");
            }
        }

        private static void Save(
            string journalRoot,
            TransactionRecord record,
            bool createOnly)
        {
            Validate(record);

            Directory.CreateDirectory(journalRoot);

            string path = GetJournalPath(
                journalRoot,
                record.TransactionId);

            string temporary =
                path + "." +
                Guid.NewGuid().ToString("N") +
                ".tmp";

            string json =
                new JavaScriptSerializer().Serialize(record);

            byte[] data =
                new UTF8Encoding(false).GetBytes(json);

            try
            {
                using (FileStream stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }

                if (createOnly)
                {
                    File.Move(temporary, path);
                }
                else
                {
                    File.Replace(temporary, path, null);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        public static TransactionRecord Create(
            string journalRoot,
            string productId,
            string productName,
            string productVersion)
        {
            DateTime now = GetJournalUtcNow();

            TransactionRecord record =
                new TransactionRecord
                {
                    JournalVersion = 1,
                    TransactionId =
                        Guid.NewGuid().ToString("N"),
                    Operation = "Install",
                    ProductId = productId,
                    ProductName = productName,
                    ProductVersion = productVersion,
                    Stage = "Prepared",
                    LastSuccessfulStage = "Prepared",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };

            Save(journalRoot, record, true);

            return record;
        }

        public static TransactionRecord Load(
            string journalRoot,
            string transactionId)
        {
            string path = GetJournalPath(
                journalRoot, transactionId);

            TransactionRecord record =
                new JavaScriptSerializer()
                    .Deserialize<TransactionRecord>(
                        File.ReadAllText(path));

            Validate(record);

            if (!String.Equals(
                record.TransactionId,
                transactionId,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Transaction identity mismatch.");

            return record;
        }

        private static bool CanTransition(
            string current,
            string next)
        {
            if (IsTerminal(current))
                return false;

            if (next == "RecoveryRequired")
                return true;

            switch (current)
            {
                case "Prepared":
                    return next == "Staging";

                case "Staging":
                    return next == "Verified";

                case "Verified":
                    return next == "Committing";

                case "Committing":
                    return next == "FilesCommitted";

                case "FilesCommitted":
                    return next == "Registered";

                case "Registered":
                    return next == "Completed";

                default:
                    return false;
            }
        }

        public static TransactionRecord Advance(
            string journalRoot,
            string transactionId,
            string nextStage,
            string error)
        {
            TransactionRecord record =
                Load(journalRoot, transactionId);

            // Once recovery commit intent exists, ordinary
            // installation advancement must not overwrite
            // the original transaction history.

            if (record.RecoveryCommitPrepared &&
                nextStage != "RecoveryRequired")
                throw new InvalidOperationException(
                    "Recovery commit must be resolved through recovery.");

            if (!CanTransition(record.Stage, nextStage))
                throw new InvalidOperationException(
                    "Invalid transaction transition: " +
                    record.Stage + " -> " + nextStage);

            DateTime now = GetJournalUtcNow();

            if (nextStage == "RecoveryRequired")
            {
                if (record.Stage != "RecoveryRequired")
                {
                    record.LastSuccessfulStage = record.Stage;
                    record.FailedAtUtc = now;
                    record.LastError = error;
                }
            }
            else
            {
                record.LastSuccessfulStage = nextStage;
                record.LastError = error;
            }

            record.Stage = nextStage;
            record.UpdatedAtUtc = now;

            Save(journalRoot, record, false);

            return record;
        }

        public static List<TransactionRecord> GetPending(
            string journalRoot)
        {
            List<TransactionRecord> pending =
                new List<TransactionRecord>();

            if (!Directory.Exists(journalRoot))
                return pending;

            foreach (string path in Directory.GetFiles(
                journalRoot, "*.json"))
            {
                string id =
                    Path.GetFileNameWithoutExtension(path);

                TransactionRecord record =
                    Load(journalRoot, id);

                if (!IsTerminal(record.Stage))
                    pending.Add(record);
            }

            return pending;
        }
    }
}