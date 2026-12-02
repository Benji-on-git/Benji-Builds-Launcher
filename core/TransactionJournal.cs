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
    }

    public static class TransactionJournal
    {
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
            DateTime now = DateTime.UtcNow;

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
            if (current == "Completed")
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

            if (!CanTransition(record.Stage, nextStage))
                throw new InvalidOperationException(
                    "Invalid transaction transition: " +
                    record.Stage + " -> " + nextStage);

            record.Stage = nextStage;
            record.LastError = error;
            record.UpdatedAtUtc = DateTime.UtcNow;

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

                if (record.Stage != "Completed")
                    pending.Add(record);
            }

            return pending;
        }
    }
}