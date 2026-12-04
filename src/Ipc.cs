// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace SevenZipPasswordHelper;

/// <summary>
/// Single-instance lock plus "show window" and "quit" signals, so a second
/// launch (or the installer) can talk to the running copy. The objects allow
/// access from both elevated and non-elevated copies in the same sign-in session.
/// </summary>
internal static class Ipc
{
    private const string MutexName = @"Local\SevenZipPasswordHelper.Instance";
    public const string ShowEventName = @"Local\SevenZipPasswordHelper.Show";
    public const string QuitEventName = @"Local\SevenZipPasswordHelper.Quit";

    private static SecurityIdentifier Everyone => new SecurityIdentifier(WellKnownSidType.WorldSid, null);

    public static Mutex OpenInstanceMutex()
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(Everyone, MutexRights.FullControl, AccessControlType.Allow));
        return new Mutex(false, MutexName, out _, security);
    }

    public static bool TryAcquire(Mutex mutex, int timeoutMs)
    {
        try
        {
            return mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            return true; // previous owner exited without releasing
        }
    }

    public static EventWaitHandle CreateEvent(string name)
    {
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(Everyone,
            EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return new EventWaitHandle(false, EventResetMode.AutoReset, name, out _, security);
    }

    public static bool Signal(string name)
    {
        try
        {
            using var e = EventWaitHandle.OpenExisting(name);
            return e.Set();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when no copy is running, waiting up to the timeout for one to exit.</summary>
    public static bool WaitForNoInstance(int timeoutMs)
    {
        using var mutex = OpenInstanceMutex();
        if (!TryAcquire(mutex, timeoutMs)) return false;
        mutex.ReleaseMutex();
        return true;
    }
}
