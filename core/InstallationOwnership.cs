using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public class InstallationOwnershipRecord
    {
        public int MarkerVersion { get; set; }
        public string TransactionId { get; set; }
        public string ProductId { get; set; }
        public string ProductVersion { get; set; }
    }

    public static class InstallationOwnership
    {
        public const string MarkerName =
            ".benjibuilds-installation.json";

        private static string GetMarkerPath(
            string applicationRoot)
        {
            return PackageManager.ResolveSafePath(
                applicationRoot,
                MarkerName);
        }

        public static void ValidatePackageInventory(
            PackageManifest manifest)
        {
            if (manifest == null || manifest.files == null)
                throw new InvalidDataException(
                    "Package inventory is missing.");

            foreach (PackageFile file in manifest.files)
            {
                if (file == null ||
                    String.IsNullOrWhiteSpace(file.path))
                    throw new InvalidDataException(
                        "Invalid package file.");

                string normalized =
                    file.path.Replace('\\', '/');

                string firstComponent =
                    normalized.Split('/')[0];

                if (String.Equals(
                    firstComponent,
                    MarkerName,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Package uses a reserved ownership path.");
            }
        }

        public static void Create(
            string applicationRoot,
            TransactionRecord transaction)
        {
            if (transaction == null)
                throw new ArgumentNullException(
                    "transaction");

            Guid id;

            if (!Guid.TryParseExact(
                transaction.TransactionId, "N", out id))
                throw new InvalidDataException(
                    "Invalid transaction ID.");

            if (transaction.Stage != "Staging")
                throw new InvalidOperationException(
                    "Ownership must be created during staging.");

            string path = GetMarkerPath(applicationRoot);

            InstallationOwnershipRecord marker =
                new InstallationOwnershipRecord
                {
                    MarkerVersion = 1,
                    TransactionId = transaction.TransactionId,
                    ProductId = transaction.ProductId,
                    ProductVersion = transaction.ProductVersion
                };

            string json =
                new JavaScriptSerializer().Serialize(marker);

            byte[] data =
                new UTF8Encoding(false).GetBytes(json);

            string temporary =
                path + "." +
                Guid.NewGuid().ToString("N") +
                ".tmp";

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

        public static InstallationOwnershipRecord Load(
            string applicationRoot)
        {
            string path = GetMarkerPath(applicationRoot);

            if (!File.Exists(path))
                throw new InvalidDataException(
                    "Installation ownership marker is missing.");

            InstallationOwnershipRecord marker =
                new JavaScriptSerializer()
                    .Deserialize<InstallationOwnershipRecord>(
                        File.ReadAllText(path));

            if (marker == null ||
                marker.MarkerVersion != 1)
                throw new InvalidDataException(
                    "Invalid installation ownership marker.");

            Guid id;

            if (!Guid.TryParseExact(
                marker.TransactionId, "N", out id))
                throw new InvalidDataException(
                    "Invalid ownership transaction ID.");

            if (String.IsNullOrWhiteSpace(marker.ProductId) ||
                String.IsNullOrWhiteSpace(marker.ProductVersion))
                throw new InvalidDataException(
                    "Invalid ownership product identity.");

            return marker;
        }

        public static void Validate(
            string applicationRoot,
            TransactionRecord transaction)
        {
            if (transaction == null)
                throw new ArgumentNullException(
                    "transaction");

            InstallationOwnershipRecord marker =
                Load(applicationRoot);

            if (!String.Equals(
                    marker.TransactionId,
                    transaction.TransactionId,
                    StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(
                    marker.ProductId,
                    transaction.ProductId,
                    StringComparison.Ordinal) ||
                !String.Equals(
                    marker.ProductVersion,
                    transaction.ProductVersion,
                    StringComparison.Ordinal))
                throw new InvalidDataException(
                    "Installation ownership mismatch.");
        }
    }
}