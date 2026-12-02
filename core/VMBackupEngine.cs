using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Activators
{
public class BackupResult
{
    public bool Success { get; set; }
    public string BackupPath { get; set; }
    public string Message { get; set; }
    public List<string> FilesBackedUp { get; set; }

    public BackupResult()
    {
        FilesBackedUp = new List<string>();
    }
}

public static class BackupEngine
{
    public static BackupResult Create(
        string pluginPath,
        string manifestPath,
        string backupRoot)
    {
        BackupResult result = new BackupResult();

        try
        {
            if (!Directory.Exists(pluginPath))
                throw new Exception("Voicemod installation not found.");

            if (!File.Exists(manifestPath))
                throw new Exception("Compatibility manifest missing.");

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            IDictionary<string, object> manifest =
                serializer.DeserializeObject(
                    File.ReadAllText(manifestPath))
                    as IDictionary<string, object>;

            if (manifest == null)
                throw new Exception("Invalid compatibility manifest.");

            if (GetValue(manifest, "hashAlgorithm") != "SHA256")
                throw new Exception("Unsupported hash algorithm.");

            object filesValue;

            if (!manifest.TryGetValue("files", out filesValue))
                throw new Exception("Backup file list missing.");

            IList files = filesValue as IList;

            if (files == null || files.Count == 0)
                throw new Exception("Invalid backup file list.");

            string sourceRoot = Path.GetFullPath(pluginPath)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            Directory.CreateDirectory(backupRoot);

            string backupFolder = Path.Combine(
                backupRoot,
                "Voicemod-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));

            Directory.CreateDirectory(backupFolder);

            result.BackupPath = backupFolder;

            foreach (object fileObject in files)
            {
                IDictionary<string, object> file =
                    fileObject as IDictionary<string, object>;

                if (file == null)
                    throw new Exception("Invalid backup entry.");

                string relativePath = GetValue(file, "path");
                string expectedHash = GetValue(file, "originalHash");

                if (String.IsNullOrEmpty(relativePath) ||
                    String.IsNullOrEmpty(expectedHash))
                    throw new Exception("Incomplete backup entry.");

                string safeRelative = relativePath.Replace(
                    '/', Path.DirectorySeparatorChar);

                if (Path.IsPathRooted(safeRelative))
                    throw new Exception("Rooted backup path rejected.");

                string source = Path.GetFullPath(
                    Path.Combine(pluginPath, safeRelative));

                if (!source.StartsWith(
                    sourceRoot,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Unsafe source path rejected.");

                if (!File.Exists(source))
                    throw new Exception(
                        "Original file missing: " + relativePath);

                string sourceHash = ComputeHash(source);

                if (!String.Equals(
                    sourceHash, expectedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Original hash mismatch: " + relativePath);

                string destination = Path.GetFullPath(
                    Path.Combine(backupFolder, safeRelative));

                string backupPrefix = Path.GetFullPath(backupFolder)
                    .TrimEnd(Path.DirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;

                if (!destination.StartsWith(
                    backupPrefix,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Unsafe backup destination.");

                string destinationDirectory =
                    Path.GetDirectoryName(destination);

                Directory.CreateDirectory(destinationDirectory);

                File.Copy(source, destination, false);

                string backupHash = ComputeHash(destination);

                if (!String.Equals(
                    sourceHash, backupHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Backup verification failed: " + relativePath);

                result.FilesBackedUp.Add(relativePath);
            }

            result.Success = true;
            result.Message = "All original files backed up and verified.";
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = ex.Message;
        }

        return result;
    }

    private static string ComputeHash(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
        {
            return BitConverter.ToString(
                sha.ComputeHash(stream)).Replace("-", "");
        }
    }

    private static string GetValue(
        IDictionary<string, object> data,
        string key)
    {
        foreach (KeyValuePair<string, object> item in data)
        {
            if (String.Equals(item.Key, key,
                StringComparison.OrdinalIgnoreCase))
                return item.Value == null
                    ? null
                    : item.Value.ToString();
        }

        return null;
    }
}

}
