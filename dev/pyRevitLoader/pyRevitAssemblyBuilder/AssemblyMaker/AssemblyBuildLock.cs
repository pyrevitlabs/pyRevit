using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace pyRevitAssemblyBuilder.AssemblyMaker
{
    /// <summary>
    /// Lets the Revit sessions of a user take turns on an extension assembly, which all sessions of
    /// one Revit year build into the same file.
    /// </summary>
    /// <remarks>
    /// A session that cannot get its turn does not wait forever, so one that hangs does not keep the
    /// others from loading. It must leave the file alone: check <see cref="IsHeld"/>.
    ///
    /// Invariant: disposed on the thread that took it, as a <see cref="Mutex"/> requires.
    /// </remarks>
    internal sealed class AssemblyBuildLock : IDisposable
    {
        internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private readonly Mutex _mutex;

        private AssemblyBuildLock(Mutex mutex)
        {
            _mutex = mutex;
        }

        /// <summary>False when the session did not get its turn, and another one may be writing the file.</summary>
        internal bool IsHeld => _mutex != null;

        internal static AssemblyBuildLock Take(string assemblyPath, TimeSpan timeout)
        {
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(false, NameFor(assemblyPath));
                if (IsFromThisUser(mutex.GetAccessControl()) && WaitFor(mutex, timeout))
                    return new AssemblyBuildLock(mutex);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is WaitHandleCannotBeOpenedException)
            {
            }

            mutex?.Dispose();
            return new AssemblyBuildLock(null);
        }

        /// <summary>
        /// Another user of the computer can work out the name, make the mutex first and never let go
        /// of it. Waiting for that one would hold up every start.
        /// </summary>
        /// <remarks>
        /// Windows makes the Administrators group the owner of what an elevated session creates, so
        /// the user is not the only owner to accept.
        /// </remarks>
        internal static bool IsFromThisUser(MutexSecurity security)
        {
            using var user = WindowsIdentity.GetCurrent();
            var owner = security.GetOwner(typeof(SecurityIdentifier));
            return user.User.Equals(owner) || user.Owner.Equals(owner);
        }

        private static bool WaitFor(Mutex mutex, TimeSpan timeout)
        {
            try
            {
                return mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        /// <summary>
        /// A global name, because a user can be signed in to Windows more than once and all of those
        /// sessions share the folder.
        /// </summary>
        private static string NameFor(string assemblyPath)
        {
            using var sha256 = SHA256.Create();
            var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(assemblyPath).ToLowerInvariant()));
            return "Global\\pyrevit-assembly-" + BitConverter.ToString(hash, 0, 8).Replace("-", string.Empty);
        }

        public void Dispose()
        {
            if (_mutex == null)
                return;
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}
