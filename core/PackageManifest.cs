using System;
using System.Collections.Generic;

namespace BenjiBuilds.Launcher
{
    public class PackageFile
    {
        public string path { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
    }

    public class PackageManifest
    {
        public int manifestVersion { get; set; }
        public string productId { get; set; }
        public string productName { get; set; }
        public string version { get; set; }
        public string publisher { get; set; }
        public string installationType { get; set; }
        public string entryPoint { get; set; }
        public List<PackageFile> files { get; set; }
    }
}
