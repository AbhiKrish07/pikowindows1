using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Assistant;

public sealed class Job(string goal)
{
    public string Goal { get; } = goal;
    public string Status { get; set; } = "Working…";
    public string Result { get; set; } = "";
    public bool Done { get; set; }
    public bool Failed { get; set; }
    public CancellationTokenSource Stop { get; } = new();
}

/// Longer jobs that run on their own while you keep working. At most three at once. Port of BackgroundJobs.
public sealed class Jobs
{
    public List<Job> All { get; } = [];
    public event Action? Changed;
    public event Action<Job>? Finished;

    public string Start(string goal, Func<Job, Action<string>, Task<ToolResult>> work)
    {
        if (All.Count(j => !j.Done) >= 3) return "Three background jobs are already running. Wait for one to finish.";
        var job = new Job(goal);
        All.Insert(0, job);
        _ = Run(job, work);
        return "Started in the background. The user can keep working; a note appears when it's done.";
    }

    async Task Run(Job job, Func<Job, Action<string>, Task<ToolResult>> work)
    {
        Changed?.Invoke();
        ToolResult result;
        try { result = await work(job, step => { job.Status = step; Changed?.Invoke(); }); }
        catch (OperationCanceledException) { result = new("Cancelled", true); }
        catch (Exception e) { result = new(e.Message, true); }
        job.Done = true;
        job.Failed = result.Failed;
        job.Result = result.Text;
        job.Status = job.Stop.IsCancellationRequested ? "Cancelled" : result.Failed ? "Couldn't finish" : "Done";
        Changed?.Invoke();
        Finished?.Invoke(job);
    }

    public void Cancel(Job job) => job.Stop.Cancel();
}

public sealed record Coder(string Id, string Name, string Arguments, string Strengths, string Program = "");
public sealed record Step(int Id, string Agent, string Task, List<int> Needs);

/// Hands a coding job to Claude Code, Codex or Gemini in one folder. Port of AgentHub.
/// The task goes in on standard input, never on the command line, and no shell reads it.
public static class Coders
{
    public static readonly Coder[] All =
    [
        new("claude", "Claude Code", "-p --permission-mode acceptEdits", "writing and changing code, refactoring, debugging, running tests, multi-file edits"),
        new("codex", "Codex", "exec --full-auto -", "writing and changing code, quick fixes, scripts, reviewing a diff"),
        new("gemini", "Gemini CLI", "", "reading and summarising large amounts of text or code, research questions"),
    ];

    /// Agents the person added. The task still goes in on standard input.
    public static List<Coder> Added(string folder)
    {
        var file = Path.Combine(folder, "windows-agents.json");
        try { return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<List<Coder>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    public static void SaveAdded(string folder, List<Coder> agents) =>
        File.WriteAllText(Path.Combine(folder, "windows-agents.json"), System.Text.Json.JsonSerializer.Serialize(agents));

    /// Set at startup, from Added.
    public static List<Coder> Extra = [];

    /// The program on this PC, or null.
    public static string? Find(string name)
    {
        if (Path.IsPathFullyQualified(name)) return File.Exists(name) ? name : null;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ending in OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd" } : [""])
            {
                var path = Path.Combine(folder.Trim('"'), name + ending);
                if (File.Exists(path)) return path;
            }
        return null;
    }

    /// A coding agent with edit permission must never start in the home folder or a drive's root.
    public static bool SafeFolder(string folder) =>
        folder.Length > 0 && Directory.Exists(folder) && Path.GetPathRoot(Path.GetFullPath(folder)) != Path.GetFullPath(folder)
        && !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);

    public static List<Step>? Parse(string reply, ISet<string> agents)
    {
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            if (JsonNode.Parse(reply[a..(b + 1)])?["steps"] is not JsonArray raw) return null;
            var steps = new List<Step>();
            foreach (var (s, i) in raw.Take(5).Select((s, i) => (s, i)))
            {
                var agent = s?["agent"]?.GetValue<string>() ?? "";
                var task = s?["task"]?.GetValue<string>() ?? "";
                if (!agents.Contains(agent) || task.Length == 0) return null;
                var id = s!["id"]?.GetValue<int>() ?? i + 1;
                steps.Add(new(id, agent, task, (s["deps"] as JsonArray)?.Select(d => d!.GetValue<int>()).Where(d => d < id).ToList() ?? []));
            }
            return steps.Count > 0 ? steps : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    public static async Task<ToolResult> Execute(string program, string arguments, string prompt, string folder, Action<string> progress, CancellationToken stop)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        void Take(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (output)
            {
                output.AppendLine(e.Data);
                if (output.Length > 200_000) output.Remove(0, output.Length - 100_000);
            }
            if (e.Data.Trim().Length > 0) progress(e.Data.Length > 120 ? e.Data[..120] : e.Data);
        }
        process.OutputDataReceived += Take;
        process.ErrorDataReceived += Take;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.StandardInput.WriteAsync(prompt.AsMemory(), stop);
            process.StandardInput.Close();
            await process.WaitForExitAsync(stop);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        lock (output) return new(output.ToString().Trim(), process.ExitCode != 0);
    }

    /// Runs the whole job: asks first, runs the steps in order giving each the results it needs, and saves a record.
    public static async Task<ToolResult> Orchestrate(string goal, string folder, ModelClient? model, string modelName, IConfirm confirm, string records,
        Action<string> progress, CancellationToken stop)
    {
        if (!SafeFolder(folder)) return new("Choose a project folder first (not your whole user folder).", true);
        var found = All.Concat(Extra).Select(c => (Coder: c, Program: Find(c.Program.Length > 0 ? c.Program : c.Id))).Where(c => c.Program is not null).ToList();
        if (found.Count == 0) return new("No coding agent is installed: I looked for claude, codex and gemini.", true);
        List<Step>? steps = null;
        if (model is not null && found.Count > 1)
        {
            progress("Choosing agents…");
            var ask = "Split this job into the fewest useful steps and give each step to the best agent.\nAgents:\n"
                + string.Join('\n', found.Select(c => $"- {c.Coder.Id}: {c.Coder.Strengths}"))
                + "\nUse 1 to 5 steps. \"deps\" lists ids of earlier steps whose results a step needs. Reply with ONLY JSON: {\"steps\":[{\"id\":1,\"agent\":\"...\",\"task\":\"...\",\"deps\":[]}]}\nJob: " + goal;
            try
            {
                var reply = await model.Chat(new JsonObject
                {
                    ["model"] = modelName, ["max_tokens"] = 700, ["temperature"] = 0.1,
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = ask }),
                }, null, stop);
                steps = Parse(reply["content"]?.GetValue<string>() ?? "", found.Select(c => c.Coder.Id).ToHashSet());
            }
            catch (ModelError) { }
        }
        steps ??= [new(1, found[0].Coder.Id, goal, [])];
        var plan = string.Join('\n', steps.Select(s => $"{s.Id}. {s.Agent}: {s.Task}"));
        // These agents change files without asking along the way, so the whole plan is allowed here first.
        if (!await confirm.Ask($"Let your coding agents change files in “{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}”?", $"{AskFirst.Shown(plan)}\n\nFolder: {folder}"))
            return new("You said no, so nothing ran.", true);

        var results = new Dictionary<int, ToolResult>();
        var waiting = steps.OrderBy(s => s.Id).ToList();
        // Steps that don't wait on each other run side by side.
        while (waiting.Count > 0)
        {
            stop.ThrowIfCancellationRequested();
            var ready = waiting.Where(s => !s.Needs.Any(n => waiting.Any(w => w.Id == n))).ToList();
            if (ready.Count == 0) ready = [waiting[0]];
            var ran = await Task.WhenAll(ready.Select(async step =>
            {
                if (step.Needs.Any(n => results.TryGetValue(n, out var r) && r.Failed)) return (step.Id, Result: new ToolResult("Skipped: an earlier step failed.", true));
                var (coder, program) = found.First(c => c.Coder.Id == step.Agent);
                var earlier = string.Join("\n\n", step.Needs.Where(results.ContainsKey).Select(n => $"Result of step {n}:\n{Tail(results[n].Text, 1500)}"));
                progress($"Step {step.Id} of {steps.Count}: {coder.Name}…");
                return (step.Id, Result: await Execute(program!, coder.Arguments, $"Job: {goal}\n{earlier}\nYour step:\n{step.Task}", folder,
                    line => progress($"{coder.Name}: {line}"), stop));
            }));
            foreach (var (id, result) in ran) results[id] = result;
            waiting.RemoveAll(ready.Contains);
        }
        var failed = results.Values.Any(r => r.Failed);
        var final = Tail(results[results.Keys.Max()].Text, 2500);
        Directory.CreateDirectory(records);
        var record = Path.Combine(records, $"{DateTime.Now:yyyy-MM-dd HHmmss} job.md");
        await File.WriteAllTextAsync(record, $"# {goal}\n\nStatus: {(failed ? "something stopped" : "finished")}\nFolder: {folder}\n\n## Steps\n{plan}\n\n## Final result\n{final}\n", stop);
        return new($"{(failed ? "Stopped partway" : "Finished")}. Saved at {record}.\n{Tail(final, 600)}", failed);
    }

    static string Tail(string s, int n) => s.Length > n ? s[^n..] : s;
}
