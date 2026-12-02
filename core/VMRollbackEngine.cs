using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Activators
{
public class RollbackResult
{
    public bool Success { get; set; }
    public string Message { get; set; }
    public List<string> RestoredFiles { get; set; }

    public RollbackResult()
    {
        RestoredFiles = new List<string>();
    }
}

internal class RestoreItem
{
    public string RelativePath;
    public string Source;
    public string Destination;
    public string OriginalHash;
    public string ModifiedHash;
    public string Temporary;
    public string Staging;
    public bool NeedsRestore;
}

public static class RollbackEngine
{
    public static RollbackResult Restore(
        string pluginPath,
        string backupPath,
        string manifestPath)
    {
        RollbackResult result = new RollbackResult();
        List<RestoreItem> items = new List<RestoreItem>();
        bool committed = false;

        try
        {
            if (!Directory.Exists(pluginPath))
                throw new Exception("Voicemod installation not found.");

            if (!Directory.Exists(backupPath))
                throw new Exception("Backup directory not found.");

            if (!File.Exists(manifestPath))
                throw new Exception("Compatibility manifest missing.");

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            IDictionary<string, object> manifest =
                serializer.DeserializeObject(
                    File.ReadAllText(manifestPath))
                    as IDictionary<string, object>;

            if (manifest == null ||
                GetValue(manifest, "hashAlgorithm") != "SHA256")
                throw new Exception("Invalid compatibility manifest.");

            object filesValue;

            if (!manifest.TryGetValue("files", out filesValue))
                throw new Exception("Backup file list missing.");

            IList files = filesValue as IList;

            if (files == null || files.Count == 0)
                throw new Exception("Invalid backup file list.");

            string pluginRoot = Path.GetFullPath(pluginPath)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            string backupRoot = Path.GetFullPath(backupPath)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            HashSet<string> uniquePaths =
                new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

            // PHASE 1: Validate every file before changing anything.

            foreach (object fileObject in files)
            {
                IDictionary<string, object> file =
                    fileObject as IDictionary<string, object>;

                if (file == null)
                    throw new Exception("Invalid backup entry.");

                string relativePath = GetValue(file, "path");
                string originalHash = GetValue(file, "originalHash");
                string modifiedHash = GetValue(file, "modifiedHash");

                if (String.IsNullOrEmpty(relativePath) ||
                    !IsValidHash(originalHash) ||
                    !IsValidHash(modifiedHash))
                    throw new Exception("Invalid verification entry.");

                string safeRelative = relativePath.Replace(
                    '/', Path.DirectorySeparatorChar);

                if (Path.IsPathRooted(safeRelative) ||
                    safeRelative.Split(
                        Path.DirectorySeparatorChar).Length == 0)
                    throw new Exception("Unsafe file path.");

                if (!uniquePaths.Add(safeRelative))
                    throw new Exception("Duplicate file path.");

                string source = Path.GetFullPath(
                    Path.Combine(backupPath, safeRelative));

                string destination = Path.GetFullPath(
                    Path.Combine(pluginPath, safeRelative));

                if (!source.StartsWith(
                    backupRoot, StringComparison.OrdinalIgnoreCase) ||
                    !destination.StartsWith(
                    pluginRoot, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("File path escapes its directory.");

                if (!File.Exists(source) ||
                    !File.Exists(destination))
                    throw new Exception(
                        "Required file missing: " + relativePath);

                if (!HashMatches(source, originalHash))
                    throw new Exception(
                        "Backup hash mismatch: " + relativePath);

                string currentHash = ComputeHash(destination);

                bool isOriginal = String.Equals(
                    currentHash, originalHash,
                    StringComparison.OrdinalIgnoreCase);

                bool isModified = String.Equals(
                    currentHash, modifiedHash,
                    StringComparison.OrdinalIgnoreCase);

                if (!isOriginal && !isModified)
                    throw new Exception(
                        "Unexpected modification: " + relativePath);

                RestoreItem item = new RestoreItem();
                item.RelativePath = relativePath;
                item.Source = source;
                item.Destination = destination;
                item.OriginalHash = originalHash;
                item.ModifiedHash = modifiedHash;
                item.NeedsRestore = isModified;

                items.Add(item);
            }

            // PHASE 2: Stage every original file.

            foreach (RestoreItem item in items)
            {
                if (!item.NeedsRestore)
                    continue;

                item.Temporary = item.Destination +
                    ".benjibuilds." +
                    Guid.NewGuid().ToString("N") + ".tmp";

                File.Copy(item.Source, item.Temporary, false);

                if (!HashMatches(
                    item.Temporary, item.OriginalHash))
                    throw new Exception(
                        "Staged file verification failed: " +
                        item.RelativePath);
            }

            // PHASE 3: Replace files while retaining recovery copies.

            foreach (RestoreItem item in items)
            {
                if (!item.NeedsRestore)
                    continue;

                if (!String.Equals(
                    ComputeHash(item.Destination),
                    item.ModifiedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Installed file changed during restoration: " +
                        item.RelativePath);

                item.Staging = item.Destination +
                    ".benjibuilds.rollback." +
                    Guid.NewGuid().ToString("N");

                File.Replace(
                    item.Temporary,
                    item.Destination,
                    item.Staging);

                item.Temporary = null;

                if (!HashMatches(
                    item.Destination, item.OriginalHash))
                    throw new Exception(
                        "Restoration verification failed: " +
                        item.RelativePath);
            }

            // PHASE 4: Commit after every replacement succeeds.

            committed = true;
            result.Success = true;
            result.Message =
                "All original files restored and verified.";

            foreach (RestoreItem item in items)
            {
                result.RestoredFiles.Add(item.RelativePath);

                if (!String.IsNullOrEmpty(item.Staging) &&
                    File.Exists(item.Staging))
                {
                    try
                    {
                        File.Delete(item.Staging);
                        item.Staging = null;
                    }
                    catch
                    {
                        result.Message +=
                            " A temporary recovery file could not be cleaned up.";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            bool recoverySucceeded = true;
            List<string> recoveryErrors = new List<string>();

            // PHASE 5: Undo completed replacements in reverse order.

            for (int i = items.Count - 1; i >= 0; i--)
            {
                RestoreItem item = items[i];

                if (String.IsNullOrEmpty(item.Staging) ||
                    !File.Exists(item.Staging))
                    continue;

                try
                {
                    if (!File.Exists(item.Destination))
                        throw new Exception(
                            "Destination missing during recovery.");

                    string rollbackTemp = item.Destination +
                        ".benjibuilds.recovery." +
                        Guid.NewGuid().ToString("N");

                    File.Replace(
                        item.Staging,
                        item.Destination,
                        rollbackTemp);

                    if (!HashMatches(
                        item.Destination, item.ModifiedHash))
                        throw new Exception(
                            "Recovery verification failed.");

                    item.Staging = null;
                    File.Delete(rollbackTemp);
                }
                catch (Exception recoveryError)
                {
                    recoverySucceeded = false;
                    recoveryErrors.Add(
                        item.RelativePath + ": " +
                        recoveryError.Message);
                }
            }

            result.Success = false;

            if (recoverySucceeded)
            {
                result.Message =
                    ex.Message +
                    " All completed changes were rolled back.";
            }
            else
            {
                result.Message =
                    ex.Message +
                    " WARNING: Automatic recovery was incomplete. " +
                    String.Join("; ", recoveryErrors.ToArray()) +
                    " Recovery files have been retained where possible.";
            }
        }
        finally
        {
            foreach (RestoreItem item in items)
            {
                if (!String.IsNullOrEmpty(item.Temporary) &&
                    File.Exists(item.Temporary))
                {
                    try { File.Delete(item.Temporary); }
                    catch { }
                }

                // Preserve staging files if recovery was incomplete.
                if (committed &&
                    !String.IsNullOrEmpty(item.Staging) &&
                    File.Exists(item.Staging))
                {
                    try { File.Delete(item.Staging); }
                    catch { }
                }
            }
        }

        return result;
    }

    private static bool IsValidHash(string hash)
    {
        if (String.IsNullOrEmpty(hash) || hash.Length != 64)
            return false;

        foreach (char c in hash)
            if (!Uri.IsHexDigit(c))
                return false;

        return true;
    }

    private static bool HashMatches(string path, string expected)
    {
        return String.Equals(
            ComputeHash(path), expected,
            StringComparison.OrdinalIgnoreCase);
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
