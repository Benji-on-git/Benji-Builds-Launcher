using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

namespace BenjiBuilds.Launcher
{
    public sealed class TransactionLock : IDisposable
    {
        private readonly Mutex mutex;
        private bool ownsMutex;
        private bool disposed;

        public bool WasAbandoned { get; private set; }

        public TransactionLock(string managedRoot)
            : this(managedRoot, TimeSpan.FromSeconds(30))
        {
        }

        public TransactionLock(
            string managedRoot,
            TimeSpan timeout)
        {
            if (String.IsNullOrWhiteSpace(managedRoot))
                throw new ArgumentException(
                    "Managed root is required.");

            string fullPath = Path.GetFullPath(managedRoot)
                .TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);

            byte[] hash;

            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(
                        fullPath.ToUpperInvariant()));
            }

            string token = BitConverter.ToString(hash)
                .Replace("-", "");

            mutex = new Mutex(
                false,
                @"Local\BenjiBuilds.Transaction." + token);

            try
            {
                ownsMutex = mutex.WaitOne(timeout);

                if (!ownsMutex)
                    throw new TimeoutException(
                        "Another application operation is in progress.");
            }
            catch (AbandonedMutexException)
            {
                ownsMutex = true;
                WasAbandoned = true;
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            if (ownsMutex)
            {
                mutex.ReleaseMutex();
                ownsMutex = false;
            }

            mutex.Dispose();
            disposed = true;
        }
    }
}