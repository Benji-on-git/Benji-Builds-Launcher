using System;
using System.IO;
using System.Text;
using System.Threading;
using BenjiBuilds.Launcher;

namespace BenjiBuilds.Tests
{
    internal static class CrashWorker
    {
        private static string scenarioRoot;
        private static string managedRoot;
        private static string journalRoot;
        private static string registryPath;
        private static string packageRoot;
        private static string requestedCheckpoint;

        private static void Configure(string root)
        {
            scenarioRoot = Path.GetFullPath(root);

            if (!Directory.Exists(scenarioRoot))
                throw new DirectoryNotFoundException(scenarioRoot);

            managedRoot = Path.Combine(
                scenarioRoot, "Applications");

            journalRoot = Path.Combine(
                scenarioRoot, "Transactions");

            registryPath = Path.Combine(
                scenarioRoot, "registry.json");

            packageRoot = Path.Combine(
                scenarioRoot, "Package");
        }

        private static void WriteSignal(
            string name,
            string content)
        {
            string path = Path.Combine(scenarioRoot, name);

            byte[] bytes = new UTF8Encoding(false)
                .GetBytes(content);

            using (FileStream stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.Read))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static void Checkpoint(
            string name,
            string transactionId)
        {
            Console.WriteLine("CHECKPOINT: " + name);
            Console.Out.Flush();

            if (!String.Equals(
                name,
                requestedCheckpoint,
                StringComparison.Ordinal))
                return;

            WriteSignal(
                "checkpoint.ready",
                name + Environment.NewLine +
                transactionId + Environment.NewLine +
                System.Diagnostics.Process
                    .GetCurrentProcess().Id);

            // Remain alive while holding the transaction lock.
            // The controller will forcibly terminate this worker.

            Thread.Sleep(Timeout.Infinite);
        }

        private static int Install()
        {
            Directory.CreateDirectory(managedRoot);
            Directory.CreateDirectory(journalRoot);

            using (TransactionLock transactionLock =
                new TransactionLock(managedRoot))
            {
                PackageManifest manifest =
                    PackageManager.LoadManifest(packageRoot);

                PackageManager.ValidatePackage(
                    packageRoot, manifest);

                InstallationOwnership.ValidatePackageInventory(
                    manifest);

                if (manifest.installationType != "standalone")
                    throw new InvalidDataException(
                        "Unsupported installation type.");

                if (manifest.files.Count < 2)
                    throw new InvalidDataException(
                        "Crash tests require at least two files.");

                if (TransactionJournal.GetPending(
                    journalRoot).Count != 0)
                    throw new InvalidOperationException(
                        "Pending transaction already exists.");

                string finalPath =
                    PackageManager.ResolveSafePath(
                        managedRoot, manifest.productId);

                if (Directory.Exists(finalPath) ||
                    File.Exists(finalPath))
                    throw new IOException(
                        "Destination already exists.");

                if (InstallationRegistry.Find(
                    registryPath,
                    managedRoot,
                    manifest.productId) != null)
                    throw new InvalidOperationException(
                        "Product already registered.");

                TransactionRecord transaction =
                    TransactionJournal.Create(
                        journalRoot,
                        manifest.productId,
                        manifest.productName,
                        manifest.version);

                string id = transaction.TransactionId;

                WriteSignal("transaction.id", id);

                Checkpoint("Prepared", id);

                TransactionMetadata.Save(
                    journalRoot, id, manifest);

                transaction = TransactionJournal.Advance(
                    journalRoot, id, "Staging", null);

                string stagingPath =
                    PackageManager.ResolveSafePath(
                        managedRoot, ".staging-" + id);

                if (Directory.Exists(stagingPath) ||
                    File.Exists(stagingPath))
                    throw new IOException(
                        "Staging destination already exists.");

                Directory.CreateDirectory(stagingPath);

                InstallationOwnership.Create(
                    stagingPath, transaction);

                int copied = 0;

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

                    copied++;

                    if (copied == 1)
                        Checkpoint("PartialCopy", id);
                }

                Checkpoint("StagingComplete", id);

                PackageManager.ValidatePackage(
                    stagingPath, manifest);

                InstallationOwnership.Validate(
                    stagingPath, transaction);

                transaction = TransactionJournal.Advance(
                    journalRoot, id, "Verified", null);

                Checkpoint("Verified", id);

                // Recovery-specific checkpoint.
                // Persist recovery intent and allow the
                // controller to terminate this process.

                if (requestedCheckpoint == "RecoveryIntent")
                {
                    RecoveryInspection inspection =
                        RecoveryEngine.Inspect(
                            managedRoot,
                            registryPath,
                            journalRoot,
                            id);

                    if (inspection.RecommendedAction !=
                            "ResumeInstallation" ||
                        !inspection.MetadataVerified ||
                        !inspection.OwnershipVerified ||
                        !inspection.FilesVerified)
                        throw new InvalidDataException(
                            "Recovery verification failed.");

                    TransactionJournal.PrepareRecoveryCommit(
                        journalRoot, id);

                    Checkpoint("RecoveryIntent", id);

                    throw new InvalidOperationException(
                        "Recovery intent checkpoint returned.");
                }

                transaction = TransactionJournal.Advance(
                    journalRoot, id, "Committing", null);

                Checkpoint("Committing", id);

                Directory.Move(stagingPath, finalPath);

                Checkpoint("DirectoryMoved", id);

                transaction = TransactionJournal.Advance(
                    journalRoot, id, "FilesCommitted", null);

                PackageManager.ValidatePackage(
                    finalPath, manifest);

                InstallationOwnership.Validate(
                    finalPath, transaction);

                string entryPoint = null;

                if (!String.IsNullOrWhiteSpace(
                    manifest.entryPoint))
                {
                    entryPoint =
                        PackageManager.ResolveSafePath(
                            finalPath, manifest.entryPoint);
                }

                InstallationResult installation =
                    new InstallationResult
                    {
                        ProductId = manifest.productId,
                        ProductName = manifest.productName,
                        Version = manifest.version,
                        InstallPath = finalPath,
                        EntryPoint = entryPoint,
                        InstalledAtUtc = DateTime.UtcNow,
                        FilesInstalled = manifest.files.Count
                    };

                InstallationRegistry.Register(
                    registryPath,
                    managedRoot,
                    installation);

                Checkpoint("RegistryWritten", id);

                TransactionJournal.Advance(
                    journalRoot, id, "Registered", null);

                TransactionJournal.Advance(
                    journalRoot, id, "Completed", null);

                Checkpoint("Completed", id);

                Console.WriteLine("INSTALLATION COMPLETED");

                return 0;
            }
        }

        private static int Recover(string transactionId)
        {
            RecoveryExecutionResult result =
                RecoveryExecutor.Execute(
                    managedRoot,
                    registryPath,
                    journalRoot,
                    transactionId);

            Console.WriteLine(
                "TransactionId: " + result.TransactionId);

            Console.WriteLine(
                "Action: " + result.Action);

            Console.WriteLine(
                "Outcome: " + result.Outcome);

            Console.WriteLine(
                "Successful: " + result.Successful);

            Console.WriteLine(
                "ChangesMade: " + result.ChangesMade);

            Console.WriteLine(
                "Message: " + result.Message);

            Console.Out.Flush();

            if (result.Successful)
                return 0;

            if (result.Outcome == "ManualReview")
                return 2;

            return 1;
        }

        private static bool ValidCheckpoint(string value)
        {
            switch (value)
            {
                case "None":
                case "Prepared":
                case "PartialCopy":
                case "StagingComplete":
                case "Verified":
                case "RecoveryIntent":
                case "Committing":
                case "DirectoryMoved":
                case "RegistryWritten":
                case "Completed":
                    return true;

                default:
                    return false;
            }
        }

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 3)
                {
                    Console.Error.WriteLine(
                        "Usage: CrashWorker.exe " +
                        "<install|recover> " +
                        "<scenarioRoot> " +
                        "<checkpoint|transactionId>");

                    return 64;
                }

                Configure(args[1]);

                if (args[0] == "install")
                {
                    requestedCheckpoint = args[2];

                    if (!ValidCheckpoint(requestedCheckpoint))
                        throw new ArgumentException(
                            "Unknown checkpoint.");

                    return Install();
                }

                if (args[0] == "recover")
                    return Recover(args[2]);

                throw new ArgumentException(
                    "Unknown worker mode.");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.ToString());

                return 1;
            }
        }
    }
}