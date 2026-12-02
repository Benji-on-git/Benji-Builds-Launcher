using System;
using System.IO;
using System.Collections.Generic;

namespace BenjiBuilds.Launcher
{
    public class UninstallationResult
    {
        public string ProductId { get; set; }
        public string ProductName { get; set; }
        public string RemovedPath { get; set; }
        public bool FilesRemoved { get; set; }
        public bool RegistryRemoved { get; set; }
        public DateTime CompletedAtUtc { get; set; }
    }

    public static class UninstallationEngine
    {
        private static void ValidateNoReparsePoints(string root)
        {
            Stack<string> pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                string current = pending.Pop();

                FileAttributes attributes =
                    File.GetAttributes(current);

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        "Uninstallation refused: reparse point detected.");

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    foreach (string entry in
                        Directory.GetFileSystemEntries(current))
                    {
                        pending.Push(entry);
                    }
                }
            }
        }

        public static UninstallationResult Uninstall(
            string registryPath,
            string managedRoot,
            string productId)
        {
            if (String.IsNullOrWhiteSpace(productId))
                throw new ArgumentException("Product ID is required.");

            if (String.Equals(
                productId,
                "benji-builds-launcher",
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The launcher cannot uninstall itself.");

            InstallationRecord record =
                InstallationRegistry.Find(
                    registryPath,
                    managedRoot,
                    productId);

            if (record == null)
                throw new InvalidOperationException(
                    "Application is not registered.");

            InstallationRegistry.ValidateManagedInstallPath(
                managedRoot,
                record.ProductId,
                record.InstallPath,
                true);

            string installPath = Path.GetFullPath(
                record.InstallPath);

            string root = Path.GetFullPath(managedRoot)
                .TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);

            if (String.Equals(
                installPath,
                root,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Cannot uninstall the managed root.");

            // Inspect the complete directory tree before deletion.
            ValidateNoReparsePoints(installPath);

            // Delete only the validated application directory.
            Directory.Delete(installPath, true);

            // Remove the registry entry only after file deletion.
            bool registryRemoved =
                InstallationRegistry.Remove(
                    registryPath,
                    managedRoot,
                    record.ProductId);

            if (!registryRemoved)
                throw new IOException(
                    "Files removed, but registry entry remains.");

            return new UninstallationResult
            {
                ProductId = record.ProductId,
                ProductName = record.ProductName,
                RemovedPath = installPath,
                FilesRemoved = true,
                RegistryRemoved = true,
                CompletedAtUtc = DateTime.UtcNow
            };
        }
    }
}
