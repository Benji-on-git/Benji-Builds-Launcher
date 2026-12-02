using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public class InstallationRecord
    {
        public string ProductId { get; set; }
        public string ProductName { get; set; }
        public string Version { get; set; }
        public string InstallPath { get; set; }
        public string EntryPoint { get; set; }
        public DateTime InstalledAtUtc { get; set; }
        public int FilesInstalled { get; set; }
    }

    public class RegistryDocument
    {
        public int registryVersion { get; set; }
        public List<InstallationRecord> installations { get; set; }
    }

    public static class InstallationRegistry
    {
        private static readonly object SyncRoot = new object();

        private sealed class RegistryMutex : IDisposable
        {
            private readonly System.Threading.Mutex mutex;
            private bool ownsMutex;

            public RegistryMutex(string registryPath)
            {
                string fullPath = Path.GetFullPath(registryPath);

                byte[] hash;

                using (System.Security.Cryptography.SHA256 sha =
                    System.Security.Cryptography.SHA256.Create())
                {
                    hash = sha.ComputeHash(
                        System.Text.Encoding.UTF8.GetBytes(
                            fullPath.ToUpperInvariant()));
                }

                string token = BitConverter.ToString(hash)
                    .Replace("-", "");

                mutex = new System.Threading.Mutex(
                    false,
                    @"Local\BenjiBuilds.Registry." + token);

                try
                {
                    ownsMutex = mutex.WaitOne(
                        TimeSpan.FromSeconds(30));

                    if (!ownsMutex)
                    {
                        throw new TimeoutException(
                            "Registry is busy. Please try again.");
                    }
                }
                catch (System.Threading.AbandonedMutexException)
                {
                    ownsMutex = true;
                }
                catch
                {
                    mutex.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                try
                {
                    if (ownsMutex)
                    {
                        mutex.ReleaseMutex();
                        ownsMutex = false;
                    }
                }
                finally
                {
                    mutex.Dispose();
                }
            }
        }


        private static string Normalize(string path)
        {
            return Path.GetFullPath(path).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
        }

        public static void ValidateManagedInstallPath(
            string managedRoot,
            string productId,
            string installPath,
            bool requireExisting)
        {
            if (String.IsNullOrWhiteSpace(productId) ||
                !Regex.IsMatch(productId,
                    @"\A[a-z0-9][a-z0-9-]{0,63}\z"))
                throw new InvalidDataException("Invalid product ID.");

            if (String.IsNullOrWhiteSpace(managedRoot) ||
                String.IsNullOrWhiteSpace(installPath))
                throw new InvalidDataException("Missing installation path.");

            string root = Normalize(managedRoot);
            string expected = Normalize(
                Path.Combine(root, productId));
            string actual = Normalize(installPath);

            if (!String.Equals(
                expected, actual,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Installation path is outside its assigned product directory.");

            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException(
                    "Managed installation root does not exist.");

            if ((File.GetAttributes(root) &
                FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    "Managed installation root cannot be a reparse point.");

            if (Directory.Exists(actual))
            {
                if ((File.GetAttributes(actual) &
                    FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        "Application directory cannot be a reparse point.");
            }
            else if (requireExisting)
            {
                throw new DirectoryNotFoundException(
                    "Managed application directory does not exist.");
            }
        }

        private static RegistryDocument Load(
            string path, string managedRoot)
        {
            if (!File.Exists(path))
            {
                return new RegistryDocument
                {
                    registryVersion = 1,
                    installations = new List<InstallationRecord>()
                };
            }

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            RegistryDocument document =
                serializer.Deserialize<RegistryDocument>(
                    File.ReadAllText(path));

            if (document == null ||
                document.registryVersion != 1 ||
                document.installations == null)
                throw new InvalidDataException(
                    "Invalid installation registry.");

            HashSet<string> ids =
                new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

            foreach (InstallationRecord record in document.installations)
            {
                if (record == null ||
                    String.IsNullOrWhiteSpace(record.ProductId) ||
                    !ids.Add(record.ProductId))
                    throw new InvalidDataException(
                        "Invalid or duplicate installation record.");

                ValidateManagedInstallPath(
                    managedRoot,
                    record.ProductId,
                    record.InstallPath,
                    false);
            }

            return document;
        }

        private static void Save(
            string path, RegistryDocument document)
        {
            string fullPath = Path.GetFullPath(path);

            string directory = Path.GetDirectoryName(fullPath);

            Directory.CreateDirectory(directory);

            string temporary = fullPath + "." +
                Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                JavaScriptSerializer serializer =
                    new JavaScriptSerializer();

                string json = serializer.Serialize(document);

                File.WriteAllText(
                    temporary,
                    json,
                    new UTF8Encoding(false));

                if (File.Exists(fullPath))
                    File.Replace(temporary, fullPath, null);
                else
                    File.Move(temporary, fullPath);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        public static void Register(
            string registryPath,
            string managedRoot,
            InstallationResult result)
        {
            if (result == null)
                throw new ArgumentNullException("result");

            ValidateManagedInstallPath(
                managedRoot,
                result.ProductId,
                result.InstallPath,
                true);

            using (new RegistryMutex(registryPath))
            lock (SyncRoot)
            {
                RegistryDocument document =
                    Load(registryPath, managedRoot);

                foreach (InstallationRecord existing
                    in document.installations)
                {
                    if (String.Equals(
                        existing.ProductId,
                        result.ProductId,
                        StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "Product is already registered.");
                }

                document.installations.Add(
                    new InstallationRecord
                    {
                        ProductId = result.ProductId,
                        ProductName = result.ProductName,
                        Version = result.Version,
                        InstallPath = Path.GetFullPath(result.InstallPath),
                        EntryPoint = result.EntryPoint,
                        InstalledAtUtc = result.InstalledAtUtc,
                        FilesInstalled = result.FilesInstalled
                    });

                Save(registryPath, document);
            }
        }

        public static List<InstallationRecord> GetAll(
            string registryPath, string managedRoot)
        {
            using (new RegistryMutex(registryPath))
            lock (SyncRoot)
            {
                return Load(registryPath, managedRoot).installations;
            }
        }

        public static InstallationRecord Find(
            string registryPath,
            string managedRoot,
            string productId)
        {
            using (new RegistryMutex(registryPath))
            lock (SyncRoot)
            {
                RegistryDocument document =
                    Load(registryPath, managedRoot);

                return document.installations.Find(
                    record => String.Equals(
                        record.ProductId,
                        productId,
                        StringComparison.OrdinalIgnoreCase));
            }
        }

        public static bool Remove(
            string registryPath,
            string managedRoot,
            string productId)
        {
            using (new RegistryMutex(registryPath))
            lock (SyncRoot)
            {
                RegistryDocument document =
                    Load(registryPath, managedRoot);

                int removed = document.installations.RemoveAll(
                    record => String.Equals(
                        record.ProductId,
                        productId,
                        StringComparison.OrdinalIgnoreCase));

                if (removed > 0)
                    Save(registryPath, document);

                return removed > 0;
            }
        }
    }
}
