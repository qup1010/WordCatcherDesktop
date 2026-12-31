using System;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Services;

// The capture surface is exclusive, but waiting for lookup should never hold it.
internal sealed class OcrCaptureFlow
{
    private int _capturing;
    private long _generation;

    public async Task RunAsync(Func<Task<CaptureResult?>> captureAsync, Func<CaptureResult, Task> showAsync)
    {
        if (Interlocked.CompareExchange(ref _capturing, 1, 0) != 0)
            return;

        var generation = Interlocked.Increment(ref _generation);
        CaptureResult? capture;
        try
        {
            capture = await captureAsync().ConfigureAwait(true);
        }
        finally
        {
            Volatile.Write(ref _capturing, 0);
        }

        if (capture != null && generation == Interlocked.Read(ref _generation))
            await showAsync(capture).ConfigureAwait(true);
    }
}
