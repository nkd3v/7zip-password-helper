// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SevenZipPasswordHelper;

/// <summary>
/// Asks for Windows Hello before a saved password is used or shown. After a
/// successful check, no further check is needed for the duration the user
/// chose (Settings.HelloGraceMinutes). Locking or signing out of Windows
/// always ends that period.
/// </summary>
internal sealed class HelloGate : IDisposable
{
    /// <summary>Choices offered in the settings window, in minutes.</summary>
    public static readonly (int Minutes, string Text)[] GraceChoices =
    {
        (0, "Every time"),
        (1, "1 minute"),
        (5, "5 minutes"),
        (15, "15 minutes"),
        (30, "30 minutes"),
        (60, "1 hour"),
        (240, "4 hours"),
        (-1, "Until I lock or sign out of Windows"),
    };

    private readonly Settings _settings;
    private DateTime? _verifiedUtc;
    private bool _busy;

    public HelloGate(Settings settings)
    {
        _settings = settings;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public void Dispose() => SystemEvents.SessionSwitch -= OnSessionSwitch;

    /// <summary>Forget the last successful check, so the next use asks again.</summary>
    public void Reset() => _verifiedUtc = null;

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Reset();
    }

    private bool WithinGrace()
    {
        if (_verifiedUtc is not DateTime t) return false;
        int minutes = _settings.HelloGraceMinutes;
        if (minutes < 0) return true; // until lock / sign-out
        return DateTime.UtcNow - t < TimeSpan.FromMinutes(minutes);
    }

    /// <summary>
    /// True when the caller may go ahead: Windows Hello is off, the last check
    /// is still within the chosen period, Hello is not set up on this PC, or
    /// the user just passed the check.
    /// </summary>
    /// <param name="always">Ask even within the grace period (for changing the setting itself).</param>
    public async Task<bool> EnsureAsync(IWin32Window owner, string message, bool always = false)
    {
        if (!_settings.RequireWindowsHello && !always) return true;
        if (!always && WithinGrace()) return true;
        if (_busy) return false; // a prompt is already showing
        _busy = true;
        try
        {
            var availability = await WindowsHello.CheckAvailabilityAsync();
            if (availability != HelloAvailability.Available)
            {
                // Without Windows Hello there is nothing to verify with; carry on as before.
                Log.Write("Windows Hello not available: " + availability);
                return true;
            }

            var result = await WindowsHello.VerifyAsync(owner.Handle, message);
            switch (result)
            {
                case HelloResult.Verified:
                    _verifiedUtc = DateTime.UtcNow;
                    return true;
                case HelloResult.Canceled:
                    return false;
                case HelloResult.RetriesExhausted:
                    Ui.Error(owner, "Windows Hello could not verify you. Try again.");
                    return false;
                case HelloResult.DeviceBusy:
                    Ui.Error(owner, "The Windows Hello device is busy. Try again.");
                    return false;
                case HelloResult.Error:
                    // The prompt could not be shown at all (logged by WindowsHello). Treat it
                    // like Hello being unavailable, so saved passwords are not locked away.
                    return true;
                default:
                    Ui.Error(owner, "Windows Hello could not verify you (" + result + ").");
                    return false;
            }
        }
        finally
        {
            _busy = false;
        }
    }

    public static async Task<string> DescribeAvailabilityAsync() =>
        await WindowsHello.CheckAvailabilityAsync() switch
        {
            HelloAvailability.Available => "",
            HelloAvailability.DeviceNotPresent or HelloAvailability.NotConfiguredForUser =>
                "Windows Hello is not set up for your account, so passwords are used without it. " +
                "Set it up in Settings > Accounts > Sign-in options.",
            HelloAvailability.DisabledByPolicy =>
                "Windows Hello is turned off by policy on this PC, so passwords are used without it.",
            _ => "Windows Hello is not available right now.",
        };
}
