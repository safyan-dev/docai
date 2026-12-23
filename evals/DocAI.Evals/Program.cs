using DocAI.Evals;

// T-30: golden-set retrieval/answer evaluation harness.
// T-32: showcase scenario harness (--scenarios) — see evals/DocAI.Evals/README.md, "Scenarios".
// Usage: dotnet run --project evals/DocAI.Evals -- [--offline|--live] [--scenarios] [--baseline <path>] [--write-baseline] [--verbose]
//   --offline (default)   host the backend in-process with FakeChatClient/FakeEmbeddingClient (no real LLM calls)
//   --live                real Gemini via the backend's configured OpenAI-compatible clients (manual/nightly lane)
//   --scenarios           run the E2E showcase scenarios (evals/scenarios/scenarios.json) instead of the golden set
//   --baseline <path>     compare against a stored baseline (default evals/baseline.json; scenarios: evals/scenarios-baseline.json); regression => exit 1
//   --write-baseline      store the current metrics as the baseline
//   --verbose             print answers and passing checks per case
// Exit codes: 0 = all gates pass, 1 = failing cases/metric gates/compliance incidents, 2 = environment/usage error.

var redteam = false;
var live = false;
var writeBaseline = false;
var verbose = false;
var scenarios = false;
string? goldenPath = null;
string? baselinePath = null;

foreach (var argument in args)
{
    switch (argument)
    {
        case "--redteam": redteam = true; break;
        case "--offline": break;
        case "--live": live = true; break;
        case "--scenarios": scenarios = true; break;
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

if (scenarios)
{
    var scenariosPath = Path.Combine(root, "evals", "scenarios", "scenarios.json");
    if (!File.Exists(scenariosPath))
    {
        Console.Error.WriteLine($"error: scenario set not found at {scenariosPath}");
        return 2;
    }

    return await ScenarioRunner.RunAsync(new ScenarioOptions(live, root, scenariosPath, baselinePath, writeBaseline, verbose), Console.Out);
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
