using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>Runs a test on a thread that may have windows.</summary>
internal static class WindowThread
{
    public static void Run(Action body)
    {
        Exception? failure = null;
        var done = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception exception) { failure = exception; }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                done.Set();
            }
            // A window that got the focus leaves Windows' text input on its thread,
            // which calls back when the thread ends and takes the process down.
            // kritzel's own window thread lasts as long as kritzel, so this one stays too,
            // and answers messages, or whoever sends it one would wait forever.
            System.Windows.Forms.Application.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(120)), "The window test did not finish.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
