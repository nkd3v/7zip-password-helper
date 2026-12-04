// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SevenZipPasswordHelper;

internal enum HelloAvailability
{
    Available = 0,
    DeviceNotPresent = 1,
    NotConfiguredForUser = 2,
    DisabledByPolicy = 3,
    DeviceBusy = 4,
    Error = -1,
}

internal enum HelloResult
{
    Verified = 0,
    DeviceNotPresent = 1,
    NotConfiguredForUser = 2,
    DisabledByPolicy = 3,
    DeviceBusy = 4,
    RetriesExhausted = 5,
    Canceled = 6,
    Error = -1,
}

/// <summary>
/// Windows Hello (face, fingerprint or PIN) through the WinRT
/// <c>Windows.Security.Credentials.UI.UserConsentVerifier</c> class.
/// Called through raw COM vtables, so the app needs no extra assemblies and
/// stays a single .NET Framework exe.
/// </summary>
internal static class WindowsHello
{
    private const string ClassName = "Windows.Security.Credentials.UI.UserConsentVerifier";

    private static Guid IID_IUserConsentVerifierStatics = new Guid("AF4F3F91-564C-4DDC-B8B5-973447627C65");
    private static Guid IID_IUserConsentVerifierInterop = new Guid("39E050C3-4E74-441A-8DC0-B81104DF949C");
    private static Guid IID_IAsyncInfo = new Guid("00000036-0000-0000-C000-000000000046");

    // Parameterised WinRT interface IDs, from the Windows SDK header windows.security.credentials.ui.h:
    // IAsyncOperation<UserConsentVerificationResult>
    private static Guid IID_IAsyncOperation_VerificationResult = new Guid("fd596ffd-2318-558f-9dbe-d21df43764a5");
    // IAsyncOperation<UserConsentVerifierAvailability>
    private static Guid IID_IAsyncOperation_Availability = new Guid("ddd384f3-d818-5d83-ab4b-32119c28587c");

    // Vtable slots. IUnknown has 3 methods and IInspectable 3 more, so a
    // WinRT interface's own methods start at slot 6.
    private const int Slot_Statics_CheckAvailabilityAsync = 6;
    private const int Slot_Interop_RequestVerificationForWindowAsync = 6;
    private const int Slot_AsyncInfo_Status = 7;
    private const int Slot_AsyncInfo_ErrorCode = 8;
    private const int Slot_AsyncOperation_GetResults = 8;

    /// <summary>Whether Windows Hello is set up and usable on this PC for this user.</summary>
    public static async Task<HelloAvailability> CheckAvailabilityAsync()
    {
        IntPtr statics = IntPtr.Zero, op = IntPtr.Zero;
        try
        {
            statics = GetFactory(IID_IUserConsentVerifierStatics);
            var check = Method<CheckAvailabilityFn>(statics, Slot_Statics_CheckAvailabilityAsync);
            Hr(check(statics, out op));
            IntPtr typed = QueryInterface(op, IID_IAsyncOperation_Availability);
            try
            {
                await WaitAsync(op).ConfigureAwait(true);
                var get = Method<GetResultsFn>(typed, Slot_AsyncOperation_GetResults);
                Hr(get(typed, out int result));
                return (HelloAvailability)result;
            }
            finally { Marshal.Release(typed); }
        }
        catch (Exception ex)
        {
            Log.Write("Windows Hello availability check failed: " + ex.Message);
            return HelloAvailability.Error;
        }
        finally
        {
            if (op != IntPtr.Zero) Marshal.Release(op);
            if (statics != IntPtr.Zero) Marshal.Release(statics);
        }
    }

    /// <summary>Shows the Windows Hello prompt, owned by <paramref name="owner"/>.</summary>
    public static async Task<HelloResult> VerifyAsync(IntPtr owner, string message)
    {
        IntPtr interop = IntPtr.Zero, op = IntPtr.Zero, hMessage = IntPtr.Zero;
        try
        {
            interop = GetFactory(IID_IUserConsentVerifierInterop);
            Hr(WindowsCreateString(message, message.Length, out hMessage));
            var request = Method<RequestForWindowFn>(interop, Slot_Interop_RequestVerificationForWindowAsync);
            var iid = IID_IAsyncOperation_VerificationResult;
            Hr(request(interop, owner, hMessage, ref iid, out op));
            await WaitAsync(op).ConfigureAwait(true);
            var get = Method<GetResultsFn>(op, Slot_AsyncOperation_GetResults);
            Hr(get(op, out int result));
            return (HelloResult)result;
        }
        catch (Exception ex)
        {
            Log.Write("Windows Hello verification failed: " + ex.Message);
            return HelloResult.Error;
        }
        finally
        {
            if (op != IntPtr.Zero) Marshal.Release(op);
            if (hMessage != IntPtr.Zero) WindowsDeleteString(hMessage);
            if (interop != IntPtr.Zero) Marshal.Release(interop);
        }
    }

    /// <summary>Waits for a WinRT async operation by polling IAsyncInfo.Status.</summary>
    private static async Task WaitAsync(IntPtr op)
    {
        IntPtr info = QueryInterface(op, IID_IAsyncInfo);
        try
        {
            var status = Method<GetIntFn>(info, Slot_AsyncInfo_Status);
            while (true)
            {
                Hr(status(info, out int s));
                switch (s)
                {
                    case 0: // Started
                        await Task.Delay(50).ConfigureAwait(true);
                        continue;
                    case 1: // Completed
                        return;
                    case 2: // Canceled
                        throw new OperationCanceledException();
                    default: // Error
                        var error = Method<GetIntFn>(info, Slot_AsyncInfo_ErrorCode);
                        error(info, out int hr);
                        throw Marshal.GetExceptionForHR(hr) ?? new COMException("WinRT operation failed", hr);
                }
            }
        }
        finally { Marshal.Release(info); }
    }

    private static IntPtr GetFactory(Guid iid)
    {
        Hr(WindowsCreateString(ClassName, ClassName.Length, out IntPtr hClass));
        try
        {
            Hr(RoGetActivationFactory(hClass, ref iid, out IntPtr factory));
            return factory;
        }
        finally { WindowsDeleteString(hClass); }
    }

    private static IntPtr QueryInterface(IntPtr obj, Guid iid)
    {
        Hr(Marshal.QueryInterface(obj, ref iid, out IntPtr result));
        return result;
    }

    private static T Method<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(obj);
        IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    private static void Hr(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckAvailabilityFn(IntPtr self, out IntPtr operation);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RequestForWindowFn(IntPtr self, IntPtr hwnd, IntPtr message, ref Guid riid, out IntPtr operation);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetResultsFn(IntPtr self, out int result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIntFn(IntPtr self, out int value);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);
}
