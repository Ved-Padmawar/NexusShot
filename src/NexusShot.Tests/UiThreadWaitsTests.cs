using System.Runtime.InteropServices;
using DirectN.Extensions.Utilities;
using NexusShot.Platform;

namespace NexusShot.Tests;

/// <summary>The UI thread's waits. A message dispatched in the middle of one painted the Library inside
/// its own paint, which destroyed the window.</summary>
public partial class UiThreadWaitsTests
{
    [Fact]
    public void AContendedLockDispatchesNoWindowMessages()
    {
        var gate = new object();
        nint window = 0;
        nint answered = -1;
        using var held = new ManualResetEventSlim();
        using var created = new ManualResetEventSlim();

        var ui = new Thread(() =>
        {
            UiThreadWaits.Install();
            using var target = new Window("waits");
            window = target.Handle.Value;
            created.Set();
            while (!held.IsSet) Thread.Yield();
            lock (gate) { }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        Assert.True(created.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        lock (gate)
        {
            held.Set();
            answered = SendMessageTimeoutW(window, 0, 0, 0, 0, 300, out _);
        }
        ui.Join();

        Assert.Equal(0, answered);
    }

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);
}
