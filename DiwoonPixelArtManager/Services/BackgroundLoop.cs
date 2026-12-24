namespace DiwoonPixelArtManager.Services;

/// <summary>
/// Repeats a round of work in the background for as long as the app runs. A round that fails is written to the log and
/// the next one still runs, so an unexpected error costs one round and not the feature. The same failure is logged
/// once, until a round works again.
/// </summary>
public static class BackgroundLoop
{
    /// <param name="name">What the loop does, for the log.</param>
    /// <param name="interval">Asked again on every round.</param>
    /// <param name="round">The first one runs at once.</param>
    public static Task Start(string name, Func<TimeSpan> interval, Func<Task> round, CancellationToken stop = default) => Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(interval());
        string? failure = null;
        do
        {
            try
            {
                await round();
                if (failure is not null) AppLog.Write($"{name} works again");
                failure = null;
            }
            catch (Exception ex)
            {
                var current = $"{ex.GetType()} {ex.TargetSite}";
                if (current != failure) AppLog.WriteDetailed($"{name} failed, trying again", ex);
                failure = current;
            }
            var next = interval();
            if (next != timer.Period) timer.Period = next;
        }
        while (await timer.WaitForNextTickAsync(stop));
    }, stop);
}
