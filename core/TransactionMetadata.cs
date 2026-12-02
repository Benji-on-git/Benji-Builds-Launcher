using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public class TransactionMetadataRecord
    {
        public int MetadataVersion { get; set; }
        public string TransactionId { get; set; }
        public string ManifestJson { get; set; }
        public string ManifestHash { get; set; }
    }

    public static class TransactionMetadata
    {
        private static string GetMetadataPath(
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
                id.ToString("N") + ".metadata");
        }

        private static string ComputeHash(string content)
        {
            using (System.Security.Cryptography.SHA256 sha =
                System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes =
                    Encoding.UTF8.GetBytes(content);

                return BitConverter.ToString(
                    sha.ComputeHash(bytes))
                    .Replace("-", "");
            }
        }

        private static void ValidateIdentity(
            TransactionRecord transaction,
            PackageManifest manifest)
        {
            if (manifest == null ||
                manifest.manifestVersion != 1)
                throw new InvalidDataException(
                    "Invalid package manifest.");

            if (!String.Equals(
                    transaction.ProductId,
                    manifest.productId,
                    StringComparison.Ordinal) ||
                !String.Equals(
                    transaction.ProductVersion,
                    manifest.version,
                    StringComparison.Ordinal) ||
                !String.Equals(
                    transaction.ProductName,
                    manifest.productName,
                    StringComparison.Ordinal))
                throw new InvalidDataException(
                    "Package and transaction identity mismatch.");

            if (!String.Equals(
                manifest.installationType,
                "standalone",
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Unsupported installation type.");

            if (manifest.files == null ||
                manifest.files.Count == 0)
                throw new InvalidDataException(
                    "Package file inventory is missing.");
        }

        public static void Save(
            string journalRoot,
            string transactionId,
            PackageManifest manifest)
        {
            TransactionRecord transaction =
                TransactionJournal.Load(
                    journalRoot, transactionId);

            if (transaction.Stage != "Prepared")
                throw new InvalidOperationException(
                    "Metadata must be saved before staging.");

            ValidateIdentity(transaction, manifest);

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            string manifestJson =
                serializer.Serialize(manifest);

            TransactionMetadataRecord metadata =
                new TransactionMetadataRecord
                {
                    MetadataVersion = 1,
                    TransactionId = transactionId,
                    ManifestJson = manifestJson,
                    ManifestHash =
                        ComputeHash(manifestJson)
                };

            string path = GetMetadataPath(
                journalRoot, transactionId);

            string temporary =
                path + "." +
                Guid.NewGuid().ToString("N") +
                ".tmp";

            byte[] data = new UTF8Encoding(false)
                .GetBytes(serializer.Serialize(metadata));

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

                File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        public static PackageManifest Load(
            string journalRoot,
            string transactionId)
        {
            TransactionRecord transaction =
                TransactionJournal.Load(
                    journalRoot, transactionId);

            string path = GetMetadataPath(
                journalRoot, transactionId);

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            TransactionMetadataRecord metadata =
                serializer.Deserialize<TransactionMetadataRecord>(
                    File.ReadAllText(path));

            if (metadata == null ||
                metadata.MetadataVersion != 1)
                throw new InvalidDataException(
                    "Invalid transaction metadata.");

            if (!String.Equals(
                metadata.TransactionId,
                transactionId,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Metadata transaction identity mismatch.");

            if (String.IsNullOrWhiteSpace(
                metadata.ManifestJson))
                throw new InvalidDataException(
                    "Stored manifest is missing.");

            if (!String.Equals(
                metadata.ManifestHash,
                ComputeHash(metadata.ManifestJson),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Stored manifest integrity check failed.");

            PackageManifest manifest =
                serializer.Deserialize<PackageManifest>(
                    metadata.ManifestJson);

            ValidateIdentity(transaction, manifest);

            return manifest;
        }
    }
}