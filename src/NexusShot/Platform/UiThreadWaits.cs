using System.Runtime.InteropServices;

namespace NexusShot.Platform;

/// <summary>
/// Makes the UI thread's managed waits plain ones. By default an STA thread dispatches window messages
/// while it waits, even for a contended lock inside the runtime, so a queued WM_PAINT could run in the
/// middle of the frame being drawn and dispose the target under it. Awaits are unaffected: the base
/// class resumes them on the thread pool, as with no context.
/// </summary>
internal sealed partial class UiThreadWaits : SynchronizationContext
{
    private UiThreadWaits() => SetWaitNotificationRequired();

    /// <summary>Applies to the calling thread.</summary>
    public static void Install() => SetSynchronizationContext(new UiThreadWaits());

    public override SynchronizationContext CreateCopy() => new UiThreadWaits();

    public override int Wait(IntPtr[] waitHandles, bool waitAll, int millisecondsTimeout) =>
        WaitForMultipleObjectsEx((uint)waitHandles.Length, waitHandles, waitAll, (uint)millisecondsTimeout, false);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WaitForMultipleObjectsEx(uint count, IntPtr[] handles,
        [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds, [MarshalAs(UnmanagedType.Bool)] bool alertable);
}
