using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Activators
{
public class InstallationResult
{
    public bool Success { get; set; }
    public string Message { get; set; }
    public string BackupPath { get; set; }
    public List<string> InstalledFiles { get; set; }

    public InstallationResult()
    {
        InstalledFiles = new List<string>();
    }
}

internal class InstallItem
{
    public string RelativePath;
    public string Destination;
    public string Temporary;
    public byte[] PatchedBytes;
    public string ModifiedHash;
}

public static class InstallationEngine
{
    public static InstallationResult Install(
        string pluginPath,
        string manifestPath,
        string backupRoot,
        string resourceRoot)
    {
        InstallationResult result = new InstallationResult();
        List<InstallItem> items = new List<InstallItem>();
        bool replacementStarted = false;

        try
        {
            // PHASE 1: Verify compatibility.

            CompatibilityResult compatibility =
                CompatibilityChecker.Check(
                    pluginPath, manifestPath);

            if (!compatibility.Compatible)
                throw new Exception(compatibility.Message);

            // PHASE 2: Create verified backup.

            BackupResult backup = BackupEngine.Create(
                pluginPath, manifestPath, backupRoot);

            if (!backup.Success)
                throw new Exception(backup.Message);

            result.BackupPath = backup.BackupPath;

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            IDictionary<string, object> manifest =
                serializer.DeserializeObject(
                    File.ReadAllText(manifestPath))
                    as IDictionary<string, object>;

            if (manifest == null)
                throw new Exception("Invalid release manifest.");

            object filesValue;

            if (!manifest.TryGetValue("files", out filesValue))
                throw new Exception("Patch file list missing.");

            IList files = filesValue as IList;

            if (files == null || files.Count == 0)
                throw new Exception("Invalid patch file list.");

            string pluginRoot = Path.GetFullPath(pluginPath)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            // PHASE 3: Generate and verify all patches.

            foreach (object fileObject in files)
            {
                IDictionary<string, object> file =
                    fileObject as IDictionary<string, object>;

                if (file == null)
                    throw new Exception("Invalid patch entry.");

                string relative = GetValue(file, "path");
                string expectedHash = GetValue(file, "modifiedHash");

                if (String.IsNullOrEmpty(relative) ||
                    !IsValidHash(expectedHash))
                    throw new Exception("Invalid patch verification entry.");

                string safeRelative = relative.Replace(
                    '/', Path.DirectorySeparatorChar);

                if (Path.IsPathRooted(safeRelative))
                    throw new Exception("Unsafe patch path.");

                string destination = Path.GetFullPath(
                    Path.Combine(pluginPath, safeRelative));

                if (!destination.StartsWith(
                    pluginRoot, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Patch path escapes installation.");

                if (!File.Exists(destination))
                    throw new Exception("Original file missing: " + relative);

                string deltaName = GetDeltaName(relative);

                string deltaPath = Path.Combine(
                    resourceRoot, deltaName);

                if (!File.Exists(deltaPath))
                    throw new Exception("Patch resource missing: " + deltaName);

                byte[] original = File.ReadAllBytes(destination);
                byte[] delta = File.ReadAllBytes(deltaPath);

                byte[] patched = PatchEngine.ApplyDelta(
                    original, delta);

                string actualHash = PatchEngine.ComputeHash(patched);

                if (!String.Equals(
                    actualHash, expectedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Patched hash verification failed: " + relative);

                InstallItem item = new InstallItem();
                item.RelativePath = relative;
                item.Destination = destination;
                item.PatchedBytes = patched;
                item.ModifiedHash = expectedHash;

                items.Add(item);
            }

            // PHASE 4: Stage all patched files.

            foreach (InstallItem item in items)
            {
                item.Temporary = item.Destination +
                    ".benjibuilds.install." +
                    Guid.NewGuid().ToString("N") + ".tmp";

                File.WriteAllBytes(
                    item.Temporary, item.PatchedBytes);

                if (!String.Equals(
                    HashFile(item.Temporary),
                    item.ModifiedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Staged patch verification failed: " +
                        item.RelativePath);
            }

            // PHASE 5: Replace original files.

            foreach (InstallItem item in items)
            {
                replacementStarted = true;

                File.Replace(
                    item.Temporary,
                    item.Destination,
                    null);

                item.Temporary = null;

                if (!String.Equals(
                    HashFile(item.Destination),
                    item.ModifiedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Installed file verification failed: " +
                        item.RelativePath);

                result.InstalledFiles.Add(item.RelativePath);
            }

            result.Success = true;
            result.Message =
                "Voicemod modifications installed and verified successfully.";
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = ex.Message;

            // PHASE 6: Automatic rollback.

            if (replacementStarted &&
                !String.IsNullOrEmpty(result.BackupPath))
            {
                try
                {
                    RollbackResult rollback =
                        RollbackEngine.Restore(
                            pluginPath,
                            result.BackupPath,
                            manifestPath);

                    if (rollback.Success)
                    {
                        result.Message +=
                            " Automatic rollback completed successfully.";
                    }
                    else
                    {
                        result.Message +=
                            " WARNING: Rollback requires attention: " +
                            rollback.Message;
                    }
                }
                catch (Exception rollbackError)
                {
                    result.Message +=
                        " CRITICAL: Rollback error: " +
                        rollbackError.Message;
                }
            }
        }
        finally
        {
            foreach (InstallItem item in items)
            {
                if (!String.IsNullOrEmpty(item.Temporary) &&
                    File.Exists(item.Temporary))
                {
                    try { File.Delete(item.Temporary); }
                    catch { }
                }
            }
        }

        return result;
    }

    private static string GetDeltaName(string path)
    {
        switch (path.Replace('\\', '/'))
        {
            case "actions/voiceChanger/voiceChanger.js":
                return "voiceChanger.bbd";

            case "actions/voiceChanger/property-inspector/inspector.html":
                return "inspector-html.bbd";

            case "actions/voiceChanger/property-inspector/inspector.js":
                return "inspector-js.bbd";

            default:
                throw new Exception(
                    "Unsupported patch target: " + path);
        }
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

    private static string HashFile(string path)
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
            if (String.Equals(
                item.Key, key,
                StringComparison.OrdinalIgnoreCase))
                return item.Value == null
                    ? null : item.Value.ToString();
        }

        return null;
    }
}
}
