using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Activators
{
public class CompatibilityResult
{
    public bool Compatible { get; set; }
    public string Message { get; set; }
    public List<string> Checks { get; set; }

    public CompatibilityResult()
    {
        Checks = new List<string>();
    }
}

public static class CompatibilityChecker
{
    public static CompatibilityResult Check(
        string pluginPath,
        string manifestPath)
    {
        CompatibilityResult result = new CompatibilityResult();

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

            string expectedVersion =
                GetValue(manifest, "pluginVersion");

            string hashAlgorithm =
                GetValue(manifest, "hashAlgorithm");

            if (hashAlgorithm != "SHA256")
                throw new Exception("Unsupported hash algorithm.");

            string installedManifest =
                Path.Combine(pluginPath, "manifest.json");

            if (!File.Exists(installedManifest))
                throw new Exception("Installed plugin manifest missing.");

            IDictionary<string, object> installed =
                serializer.DeserializeObject(
                    File.ReadAllText(installedManifest))
                    as IDictionary<string, object>;

            if (installed == null)
                throw new Exception("Invalid installed plugin manifest.");

            string installedVersion =
                GetValue(installed, "Version");

            if (installedVersion != expectedVersion)
                throw new Exception(
                    "Unsupported Voicemod version: " + installedVersion);

            result.Checks.Add(
                "PASS: Voicemod version " + installedVersion);

            object filesValue;

            if (!manifest.TryGetValue("files", out filesValue))
                throw new Exception("File verification list missing.");

            IList files = filesValue as IList;

            if (files == null || files.Count == 0)
                throw new Exception("Invalid file verification list.");

            string root = Path.GetFullPath(pluginPath)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            foreach (object fileObject in files)
            {
                IDictionary<string, object> file =
                    fileObject as IDictionary<string, object>;

                if (file == null)
                    throw new Exception("Invalid file entry.");

                string relativePath = GetValue(file, "path");
                string expectedHash = GetValue(file, "originalHash");

                if (String.IsNullOrEmpty(relativePath) ||
                    String.IsNullOrEmpty(expectedHash))
                    throw new Exception("Incomplete file entry.");

                string fullPath = Path.GetFullPath(
                    Path.Combine(pluginPath,
                        relativePath.Replace('/', Path.DirectorySeparatorChar)));

                if (!fullPath.StartsWith(
                    root, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Unsafe file path detected.");

                if (!File.Exists(fullPath))
                    throw new Exception(
                        "Required file missing: " + relativePath);

                string actualHash;

                using (SHA256 sha = SHA256.Create())
                using (FileStream stream = File.OpenRead(fullPath))
                {
                    actualHash = BitConverter.ToString(
                        sha.ComputeHash(stream)).Replace("-", "");
                }

                if (!String.Equals(
                    actualHash, expectedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new Exception(
                        "Original file hash mismatch: " + relativePath);

                result.Checks.Add(
                    "PASS: " + relativePath);
            }

            result.Compatible = true;
            result.Message = "Compatibility verified successfully.";
        }
        catch (Exception ex)
        {
            result.Compatible = false;
            result.Message = ex.Message;
        }

        return result;
    }

    private static string GetValue(
        IDictionary<string, object> data,
        string key)
    {
        foreach (KeyValuePair<string, object> item in data)
        {
            if (String.Equals(item.Key, key,
                StringComparison.OrdinalIgnoreCase))
                return item.Value == null ? null : item.Value.ToString();
        }

        return null;
    }
}

}
