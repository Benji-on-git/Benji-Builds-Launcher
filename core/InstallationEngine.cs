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

