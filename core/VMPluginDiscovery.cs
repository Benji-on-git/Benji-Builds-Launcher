using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Activators
{
public class PluginInstallation
{
    public string Path { get; set; }
    public string UUID { get; set; }
    public string Name { get; set; }
    public string Version { get; set; }
}

public static class PluginDiscovery
{
    private const string TargetFolder =
        "net.voicemod.windowsdesktop.sdPlugin";

    private const string TargetAction =
        "net.voicemod.windowsdesktop.addvoice";

    public static List<PluginInstallation> Find()
    {
        List<PluginInstallation> results =
            new List<PluginInstallation>();

        string[] roots = {
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                "Elgato", "StreamDeck", "Plugins"),

            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Elgato", "StreamDeck", "Plugins"),

            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles),
                "Elgato", "StreamDeck", "Plugins"),

            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFilesX86),
                "Elgato", "StreamDeck", "Plugins")
        };

        JavaScriptSerializer serializer =
            new JavaScriptSerializer();

        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
                continue;

            foreach (string directory in
                Directory.GetDirectories(root))
            {
                if (!String.Equals(
                    System.IO.Path.GetFileName(directory),
                    TargetFolder,
                    StringComparison.OrdinalIgnoreCase))
                    continue;

                string manifestPath =
                    Path.Combine(directory, "manifest.json");

                if (!File.Exists(manifestPath))
                    continue;

                try
                {
                    string json = File.ReadAllText(manifestPath);

                    IDictionary<string, object> manifest =
                        serializer.DeserializeObject(json)
                        as IDictionary<string, object>;

                    if (manifest == null)
                        continue;

                    string name = GetValue(manifest, "Name");
                    string version = GetValue(manifest, "Version");

                    if (!String.Equals(
                        name, "Voicemod",
                        StringComparison.OrdinalIgnoreCase))
                        continue;

                    object actionsValue;

                    if (!manifest.TryGetValue(
                        "Actions", out actionsValue))
                        continue;

                    IEnumerable actions =
                        actionsValue as IEnumerable;

                    if (actions == null)
                        continue;

                    bool actionFound = false;

                    foreach (object actionObject in actions)
                    {
                        IDictionary<string, object> action =
                            actionObject as IDictionary<string, object>;

                        if (action == null)
                            continue;

                        string actionUUID =
                            GetValue(action, "UUID");

                        if (String.Equals(
                            actionUUID,
                            TargetAction,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            actionFound = true;
                            break;
                        }
                    }

                    if (!actionFound)
                        continue;

                    results.Add(new PluginInstallation
                    {
                        Path = directory,
                        UUID = TargetFolder,
                        Name = name,
                        Version = version
                    });
                }
                catch
                {
                    // Ignore invalid or unreadable manifests.
                }
            }
        }

        return results;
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
            {
                return item.Value == null
                    ? null
                    : item.Value.ToString();
            }
        }

        return null;
    }
}

}
