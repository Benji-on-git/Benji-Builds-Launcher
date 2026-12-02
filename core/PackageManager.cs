using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public static class PackageManager
    {
        public static PackageManifest LoadManifest(
            string packageRoot)
        {
            string manifestPath = Path.Combine(
                packageRoot, "manifest.json");

            if (!File.Exists(manifestPath))
                throw new FileNotFoundException(
                    "Package manifest not found.");

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            PackageManifest manifest =
                serializer.Deserialize<PackageManifest>(
                    File.ReadAllText(manifestPath));

            if (manifest == null)
                throw new InvalidDataException(
                    "Invalid package manifest.");

            if (manifest.manifestVersion != 1)
                throw new InvalidDataException(
                    "Unsupported manifest version.");

            if (String.IsNullOrWhiteSpace(manifest.productId) ||
                !Regex.IsMatch(manifest.productId,
                    @"\A[a-z0-9][a-z0-9-]{0,63}\z"))
                throw new InvalidDataException(
                    "Invalid product ID.");

            if (String.IsNullOrWhiteSpace(manifest.productName))
                throw new InvalidDataException(
                    "Missing product name.");

            Version parsedVersion;

            if (!Version.TryParse(
                manifest.version, out parsedVersion))
                throw new InvalidDataException(
                    "Invalid package version.");

            if (manifest.files == null ||
                manifest.files.Count == 0)
                throw new InvalidDataException(
                    "Package contains no files.");

            return manifest;
        }

        public static string ResolveSafePath(
            string root, string relativePath)
        {
            if (String.IsNullOrWhiteSpace(relativePath) ||
                Path.IsPathRooted(relativePath) ||
                relativePath.Contains(":"))
                throw new InvalidDataException(
                    "Invalid package file path.");

            string[] segments = relativePath.Split(
                new char[] { '/', '\\' });

            foreach (string segment in segments)
            {
                if (String.IsNullOrWhiteSpace(segment) ||
                    segment == "." ||
                    segment == ".." ||
                    segment.EndsWith(".") ||
                    segment.EndsWith(" ") ||
                    segment.IndexOfAny(
                        Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(segment,
                        @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                        RegexOptions.IgnoreCase))
                    throw new InvalidDataException(
                        "Unsafe package file path.");
            }

            string fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            string fullPath = Path.GetFullPath(
                Path.Combine(fullRoot, relativePath));

            if (!fullPath.StartsWith(fullRoot,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Package path escapes its directory.");

            string current = fullRoot;

            if ((File.GetAttributes(current) &
                FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    "Package root is a reparse point.");

            foreach (string segment in segments)
            {
                current = Path.Combine(current, segment);

                if (File.Exists(current) ||
                    Directory.Exists(current))
                {
                    if ((File.GetAttributes(current) &
                        FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException(
                            "Package contains a reparse point.");
                }
            }

            return fullPath;
        }

        public static string ComputeSHA256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(
                    sha.ComputeHash(stream))
                    .Replace("-", "");
            }
        }

        public static void ValidatePackage(
            string packageRoot,
            PackageManifest manifest)
        {
            HashSet<string> seenPaths =
                new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

            foreach (PackageFile file in manifest.files)
            {
                if (file == null)
                    throw new InvalidDataException(
                        "Invalid file entry.");

                string fullPath = ResolveSafePath(
                    packageRoot, file.path);

                if (!seenPaths.Add(fullPath))
                    throw new InvalidDataException(
                        "Duplicate package file: " + file.path);

                if (!File.Exists(fullPath))
                    throw new FileNotFoundException(
                        "Missing package file: " + file.path);

                if (file.size < 0 ||
                    new FileInfo(fullPath).Length != file.size)
                    throw new InvalidDataException(
                        "File size mismatch: " + file.path);

                if (String.IsNullOrWhiteSpace(file.sha256) ||
                    !Regex.IsMatch(file.sha256,
                        @"\A[0-9a-fA-F]{64}\z"))
                    throw new InvalidDataException(
                        "Invalid SHA256 value: " + file.path);

                string actualHash = ComputeSHA256(fullPath);

                if (!String.Equals(actualHash,
                    file.sha256,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "SHA256 mismatch: " + file.path);
            }

            if (!String.IsNullOrWhiteSpace(manifest.entryPoint))
            {
                string entryPoint = ResolveSafePath(
                    packageRoot, manifest.entryPoint);

                if (!seenPaths.Contains(entryPoint))
                    throw new InvalidDataException(
                        "Entry point is not a verified package file.");
            }
        }
    }
}
