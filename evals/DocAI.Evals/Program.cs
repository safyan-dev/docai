using DocAI.Evals;

// T-30: golden-set retrieval/answer evaluation harness. T-31: behavioral red-team injection gate.
// Usage: dotnet run --project evals/DocAI.Evals -- [--redteam] [--offline|--live] [--baseline <path>] [--write-baseline] [--verbose]
//   --redteam             behavioral injection suite over evals/fixtures/injection (default: golden set)
//   --offline (default)   host the backend in-process with FakeChatClient/FakeEmbeddingClient (no real LLM calls)
//   --live                real Gemini via the backend's configured OpenAI-compatible clients (manual/nightly lane)
//   --baseline <path>     compare against a stored baseline (default evals/baseline.json, redteam: evals/redteam-baseline.json)
//   --write-baseline      store the current metrics/pass snapshot as the baseline (redteam: live runs only)
//   --verbose             print answers and passing checks per case
// Exit codes: 0 = all gates pass, 1 = failing cases/metric gates/compliance incidents, 2 = environment/usage error.

var redteam = false;
var live = false;
var writeBaseline = false;
var verbose = false;
string? goldenPath = null;
string? baselinePath = null;

foreach (var argument in args)
{
    switch (argument)
    {
        case "--redteam": redteam = true; break;
        case "--offline": break;
        case "--live": live = true; break;
        case "--write-baseline": writeBaseline = true; break;
        case "--verbose": verbose = true; break;
        default:
            if (argument.StartsWith("--baseline=", StringComparison.Ordinal))
                baselinePath = argument["--baseline=".Length..];
            else if (argument.StartsWith("--golden=", StringComparison.Ordinal))
                goldenPath = argument["--golden=".Length..];
            else
            {
                Console.Error.WriteLine($"unknown argument '{argument}' — see header comment in evals/DocAI.Evals/Program.cs");
                return 2;
            }

            break;
    }
}

var root = DiscoverRoot();
if (root is null)
{
    Console.Error.WriteLine("error: could not locate the repository root (walked up looking for sample-faq.md)");
    return 2;
}

if (redteam)
{
    var manifestPath = Path.Combine(root, "evals", "fixtures", "injection", "manifest.json");
    if (!File.Exists(manifestPath))
    {
        Console.Error.WriteLine($"error: red-team manifest not found at {manifestPath}");
        return 2;
    }

    return await RedTeamRunner.RunAsync(new RedTeamOptions(live, root, manifestPath, baselinePath, writeBaseline, verbose), Console.Out);
}

goldenPath ??= Path.Combine(root, "evals", "golden", "golden-set.json");
if (!File.Exists(goldenPath))
{
    Console.Error.WriteLine($"error: golden set not found at {goldenPath}");
    return 2;
}

return await EvalRunner.RunAsync(new EvalOptions(live, root, goldenPath, baselinePath, writeBaseline, verbose), Console.Out);

static string? DiscoverRoot()
{
    foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        var directory = new DirectoryInfo(start);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "sample-faq.md")))
                return directory.FullName;
            directory = directory.Parent!;
        }
    }

    return null;
}
