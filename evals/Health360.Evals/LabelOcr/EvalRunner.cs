using System.Diagnostics;
using Health360.Server.Ai;

namespace Health360.Evals.LabelOcr;

/// <summary>Reads one stripped photo; in a live run, <see cref="LabelOcrReader.ReadAsync"/>.</summary>
public delegate Task<LabelOcrResult> ReadLabel(byte[] jpeg, CancellationToken cancellationToken);

/// <summary>Sends each photo through the reader and keeps every answer whole.</summary>
public static class EvalRunner
{
    public static async Task<EvalResults> RunAsync(
        IReadOnlyList<EvalCase> cases,
        Func<EvalCase, byte[]> loadPhoto,
        ReadLabel read,
        int concurrency,
        string? requestedModel,
        TimeProvider time,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(loadPhoto);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);

        var startedAt = time.GetUtcNow();
        var results = new EvalCaseResult[cases.Count];
        var done = 0;
        await Parallel.ForAsync(0, cases.Count, new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken }, async (i, ct) =>
        {
            var c = cases[i];
            var jpeg = loadPhoto(c);
            var watch = Stopwatch.StartNew();
            var result = await read(jpeg, ct).ConfigureAwait(false);
            results[i] = new EvalCaseResult(
                c.Id,
                EvalPhotos.Sha256(jpeg),
                result.Outcome.ToString(),
                result.Model,
                result.Usage.InputTokens,
                result.Usage.OutputTokens,
                Math.Round(watch.Elapsed.TotalSeconds, 2),
                result.Response?.Reading,
                result.Response?.Issues ?? []);

            // The id and outcome only: the reading stays in the results file.
            progress?.Invoke($"[{Interlocked.Increment(ref done)}/{cases.Count}] {c.Id}: {result.Outcome}");
        }).ConfigureAwait(false);

        return new EvalResults(1, startedAt, requestedModel, results);
    }
}
