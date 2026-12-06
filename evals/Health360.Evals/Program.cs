using Health360.Evals.LabelOcr;

// AI evals against the live Anthropic API (PLAN.md §5). Never run by the default test suite.
//
//   ANTHROPIC_API_KEY=... dotnet run --project evals/Health360.Evals -c Release -- label-ocr run
//
// See evals/label-ocr/README.md.
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

if (args.Length == 0 || args[0] != "label-ocr")
{
    Console.Error.WriteLine(LabelOcrCommand.Usage);
    return 2;
}

return await LabelOcrCommand.RunAsync(args[1..], Console.Out, Console.Error, cancel.Token);
