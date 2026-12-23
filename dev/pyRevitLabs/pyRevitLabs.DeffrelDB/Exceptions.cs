using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace pyRevitLabs.DeffrelDB {
    public class DeffrelDBException : Exception {
        public DeffrelDBException() { }

        public DeffrelDBException(string message) : base(message) { }

        public DeffrelDBException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>
    /// Thrown when the data file could not be read within the I/O timeout, for example while a sync
    /// client holds it. The last file error, when there is one, is the inner exception.
    /// Derives from <see cref="TimeoutException"/> so existing handlers keep working.
    /// </summary>
    public class ReadTimeoutException : TimeoutException {
        public ReadTimeoutException() { }

        public ReadTimeoutException(string message) : base(message) { }

        public ReadTimeoutException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>
    /// Thrown when waiting for another writer's database lock to be released exceeds the I/O timeout.
    /// Failing to delete the caller's own lock after a write is not this exception: the data
    /// has already been written, so that failure stays a plain <see cref="TimeoutException"/>.
    /// Derives from <see cref="TimeoutException"/> so existing handlers keep working.
    /// </summary>
    public class LockWaitTimeoutException : TimeoutException {
        public LockWaitTimeoutException() { }

        public LockWaitTimeoutException(string message) : base(message) { }

        public LockWaitTimeoutException(string message, Exception innerException) : base(message, innerException) { }
    }

    public class AccessRestrictedException : DeffrelDBException {
        public AccessRestrictedException() { }

        public AccessRestrictedException(ConnectionLock newLock, ConnectionLock restrictingLock) {
            NewLock = newLock;
            RestrictingLock = restrictingLock;
        }

        public ConnectionLock NewLock { get; set; }
        public ConnectionLock RestrictingLock { get; set; }

        public override string Message {
            get {
                return string.Format("Requested lock {0} is restricted by {1}", NewLock, RestrictingLock);
            }
        }
    }

    public class AccessRestrictedByExistingLockException : DeffrelDBException {
        public AccessRestrictedByExistingLockException() { }

        public AccessRestrictedByExistingLockException(ConnectionLock newLock, ConnectionLock restrictingLock) {
            NewLock = newLock;
            RestrictingLock = restrictingLock;
        }

        public ConnectionLock NewLock { get; set; }
        public ConnectionLock RestrictingLock { get; set; }

        public override string Message {
            get {
                return string.Format("Requested lock {0} is not on the same path as active connection lock"
                                     + " {1}. Active lock must be released first.", NewLock, RestrictingLock);
            }
        }
    }


}
