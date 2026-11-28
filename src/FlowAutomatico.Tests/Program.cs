using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlowAutomatico;

Report.Check(GraphRejectsCycle(), "reject cycles");
Report.Check(GraphRejectsTraversal(), "reject invalid paths");
Report.Check(await DryRunWritesNothing(), "dry-run writes nothing");
Report.Check(await ApprovalCannotBeBypassed(), "approval cannot be bypassed");
Report.Check(await DeleteAndUndo(), "delete backup and undo");
Report.Check(await NetworkLossThenResume(), "network loss keeps finished steps");
Report.Check(await CancellationStopsLaterSteps(), "cancellation stops later steps");
Report.Check(await DiskFailureIsReported(), "disk failure is reported");
Report.Check(await UnicodeAndLargeFile(), "unicode path and large file");
Report.Check(await BranchFollowsTrueEdge(), "branch follows the matching edge");
Report.Check(ConcurrentTriggersDoNotOverlap(), "concurrent triggers queue");
Report.Check(MigrationPreservesWorkflow(), "store migration");
Report.Check(SecretsStayOutOfExports(), "exports and logs redact secrets");
Report.Check(await ProviderFailures(), "provider auth, rate limit, malformed response, and budget");
Report.Check(await LicenseActivation(), "license activation and refund");
Report.Check(DpapiRoundTrip(), "DPAPI round trip");
Report.Check(await UpdateCases(), "update acceptance cases");
Report.Check(InstallLeavesUserData(), "uninstall keeps user data");
Report.Check(CredentialRoundTrip(), "credential manager round trip");
Report.Check(TriggerRegistrationIsLocal(), "trigger registration records");
Report.Check(FolderTriggerRejectsOutsidePath(), "folder trigger stays in the allowed folder");
Report.Check(FolderEventIgnoresChangedAndOutsidePath(), "folder event ignores changes and outside paths");
Report.Check(JunctionOutsideAllowedRootIsRejected(), "junction outside an allowed folder is rejected");
Report.Check(await UndoStaysOnTheSelectedWorkflow(), "undo stays on the selected workflow");
Report.Check(PinnedKeyMatchesPrivateKey(), "pinned update key matches the private key");
Report.Check(CrashFileRecordsTheFailure(), "crash file records the step and redacts secrets");

Console.WriteLine(Report.Failed == 0 ? "ALL PASSED" : Report.Failed + " FAILED");
return Report.Failed == 0 ? 0 : 1;

static bool GraphRejectsCycle()
{
    var workflow = Workflow("C:\\allowed");
    var a = Node(workflow, NodeTypes.ManualStart);
    var b = Node(workflow, NodeTypes.SetVariable);
    workflow.Edges.Add(new EdgeRecord { Source = a.Id, Target = b.Id });
    workflow.Edges.Add(new EdgeRecord { Source = b.Id, Target = a.Id });
    return GraphValidator.Validate(workflow).Any(e => e.Contains("cycle", StringComparison.OrdinalIgnoreCase));
}

static bool GraphRejectsTraversal()
{
    var workflow = Workflow("C:\\allowed");
    Node(workflow, NodeTypes.ManualStart);
    var read = Node(workflow, NodeTypes.ReadFile);
    read.Config["path"] = @"C:\allowed\..\Windows\notepad.exe";
    var errors = GraphValidator.Validate(workflow);
    var direct = PathSandbox.TryResolve(@"\\server\share\a.txt", [@"C:\allowed"], out _, out _);
    var stream = PathSandbox.TryResolve(@"C:\allowed\file.txt:secret", [@"C:\allowed"], out _, out _);
    return errors.Any(e => e.Contains("traversal", StringComparison.OrdinalIgnoreCase) || e.Contains("outside", StringComparison.OrdinalIgnoreCase) || e.Contains("allowed", StringComparison.OrdinalIgnoreCase))
        && !direct && !stream;
}

static async Task<bool> DryRunWritesNothing()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var target = Path.Combine(allowed, "note.txt");
    File.WriteAllText(target, "keep");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var delete = Node(workflow, NodeTypes.DeleteFile);
    delete.Config["path"] = target;
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = delete.Id });
    store.SaveWorkflow(workflow);
    var run = new RunDocument { WorkflowId = workflow.Id, DryRun = true, StartMode = "manual" };
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    var backups = Directory.Exists(Path.Combine(store.Root, "backups"))
        ? Directory.EnumerateFileSystemEntries(Path.Combine(store.Root, "backups")).Any()
        : false;
    return outcome.Status == RunStatus.DryRunCompleted && File.ReadAllText(target) == "keep" && !backups;
}

static async Task<bool> ApprovalCannotBeBypassed()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var target = Path.Combine(allowed, "note.txt");
    File.WriteAllText(target, "keep");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var delete = Node(workflow, NodeTypes.DeleteFile);
    delete.Config["path"] = target;
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = delete.Id });
    var run = new RunDocument { WorkflowId = workflow.Id, StartMode = "manual" };
    store.SaveRun(run);
    AtomicFile.Write(Path.Combine(store.Root, "approvals", run.Id + "_" + delete.Id + ".json"),
        JsonSerializer.Serialize(new ApprovalRecord { RunId = run.Id, NodeId = delete.Id, Granted = true, Source = "skip" }, JsonOptions.File));
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    var forgedKept = outcome.Status == RunStatus.WaitingForApproval && File.Exists(target);
    var rejected = false;
    try
    {
        store.SaveApproval(new ApprovalRecord { RunId = run.Id, NodeId = delete.Id, Granted = true, Source = "worker" });
    }
    catch (InvalidOperationException)
    {
        rejected = true;
    }
    store.SaveApproval(new ApprovalRecord { RunId = run.Id, NodeId = delete.Id, Granted = true, Source = "review-screen" });
    var resumed = await engine.ExecuteAsync(workflow, store.LoadRun(run.Id)!, CancellationToken.None);
    return forgedKept && rejected && resumed.Status == RunStatus.Completed && !File.Exists(target);
}

static async Task<bool> DeleteAndUndo()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var target = Path.Combine(allowed, "note.txt");
    File.WriteAllText(target, "hello");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var files = new DiskWorkflowFiles(Path.Combine(store.Root, "backups"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var delete = Node(workflow, NodeTypes.DeleteFile);
    delete.Config["path"] = target;
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = delete.Id });
    var run = new RunDocument { WorkflowId = workflow.Id };
    store.SaveRun(run);
    store.SaveApproval(new ApprovalRecord { RunId = run.Id, NodeId = delete.Id, Granted = true, Source = "review-screen" });
    var engine = new WorkflowEngine(store, files, new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    var undone = engine.UndoLatest();
    return outcome.Status == RunStatus.Completed && undone && File.ReadAllText(target) == "hello";
}

static async Task<bool> NetworkLossThenResume()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var source = Path.Combine(allowed, "source.txt");
    File.WriteAllText(source, "alpha");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var read = Node(workflow, NodeTypes.ReadFile);
    read.Config["path"] = source;
    read.Config["variable"] = "text";
    var extract = Node(workflow, NodeTypes.AiExtract);
    extract.Config["inputVariable"] = "text";
    extract.Config["variable"] = "extract";
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = read.Id });
    workflow.Edges.Add(new EdgeRecord { Source = read.Id, Target = extract.Id });
    var calls = 0;
    var ai = new FakeAi
    {
        Handle = _ =>
        {
            calls++;
            if (calls == 1)
                throw new AiNetworkException();
            return new GenerateResult { Text = "beta" };
        }
    };
    var run = new RunDocument { WorkflowId = workflow.Id };
    store.SaveRun(run);
    store.SaveApproval(new ApprovalRecord { RunId = run.Id, NodeId = extract.Id, Granted = true, Source = "review-screen" });
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), ai);
    var first = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    var saved = store.LoadRun(run.Id)!;
    var completed = saved.CompletedNodeIds.ToList();
    var second = await engine.ExecuteAsync(workflow, saved, CancellationToken.None);
    var after = store.LoadRun(run.Id)!;
    return first.Status == RunStatus.Failed
        && completed.Contains(read.Id)
        && !completed.Contains(extract.Id)
        && second.Status == RunStatus.Completed
        && after.Variables["extract"] == "beta"
        && File.ReadAllText(source) == "alpha";
}

static async Task<bool> CancellationStopsLaterSteps()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var target = Path.Combine(allowed, "out.txt");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var write = Node(workflow, NodeTypes.WriteFile);
    write.Config["path"] = target;
    write.Config["content"] = "nope";
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = write.Id });
    var run = new RunDocument { WorkflowId = workflow.Id };
    var cts = new CancellationTokenSource();
    cts.Cancel();
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());
    try
    {
        await engine.ExecuteAsync(workflow, run, cts.Token);
        return false;
    }
    catch (OperationCanceledException)
    {
        return !File.Exists(target);
    }
}

static async Task<bool> DiskFailureIsReported()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var write = Node(workflow, NodeTypes.WriteFile);
    write.Config["path"] = Path.Combine(allowed, "out.txt");
    write.Config["content"] = "x";
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = write.Id });
    var run = new RunDocument { WorkflowId = workflow.Id };
    var engine = new WorkflowEngine(store, new DiskFullFiles(new DiskWorkflowFiles(Path.Combine(store.Root, "backups"))), new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    return outcome.Status == RunStatus.Failed && (outcome.Message ?? "").Contains("disk", StringComparison.OrdinalIgnoreCase);
}

static async Task<bool> UnicodeAndLargeFile()
{
    var root = Temp();
    var allowed = Path.Combine(root, "café files");
    Directory.CreateDirectory(allowed);
    var source = Path.Combine(allowed, "nöt.txt");
    var payload = new string('å', 2_000_000);
    File.WriteAllText(source, payload);
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = Workflow(allowed);
    var start = Node(workflow, NodeTypes.ManualStart);
    var read = Node(workflow, NodeTypes.ReadFile);
    read.Config["path"] = source;
    read.Config["variable"] = "text";
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = read.Id });
    var run = new RunDocument { WorkflowId = workflow.Id };
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    var saved = store.LoadRun(run.Id)!;
    return outcome.Status == RunStatus.Completed && saved.Variables["text"].Length == payload.Length;
}

static async Task<bool> BranchFollowsTrueEdge()
{
    var root = Temp();
    var store = new DocumentStore(Path.Combine(root, "data"));
    var workflow = new WorkflowDocument { Name = "branch" };
    var start = Node(workflow, NodeTypes.ManualStart);
    var compare = Node(workflow, NodeTypes.Compare);
    compare.Config["left"] = "2";
    compare.Config["right"] = "1";
    compare.Config["op"] = "gt";
    var yes = Node(workflow, NodeTypes.SetVariable);
    yes.Config["name"] = "path";
    yes.Config["value"] = "yes";
    var no = Node(workflow, NodeTypes.SetVariable);
    no.Config["name"] = "path";
    no.Config["value"] = "no";
    workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = compare.Id });
    workflow.Edges.Add(new EdgeRecord { Source = compare.Id, Target = yes.Id, When = "true" });
    workflow.Edges.Add(new EdgeRecord { Source = compare.Id, Target = no.Id, When = "false" });
    var run = new RunDocument { WorkflowId = workflow.Id };
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());
    var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
    return outcome.Status == RunStatus.Completed && store.LoadRun(run.Id)!.Variables["path"] == "yes";
}

static bool ConcurrentTriggersDoNotOverlap()
{
    var store = new DocumentStore(Path.Combine(Temp(), "data"));
    var workflow = new WorkflowDocument();
    store.SaveWorkflow(workflow);
    var active = 0;
    var max = 0;
    var coordinator = new TriggerCoordinator(store);
    string Execute(RunDocument run)
    {
        var now = Interlocked.Increment(ref active);
        while (true)
        {
            var seen = max;
            if (now <= seen || Interlocked.CompareExchange(ref max, now, seen) == seen)
                break;
        }
        Thread.Sleep(80);
        Interlocked.Decrement(ref active);
        run.Status = RunStatus.Completed;
        store.SaveRun(run);
        return run.Status;
    }
    var first = Task.Run(() => coordinator.Submit(new RunDocument { WorkflowId = workflow.Id }, Execute));
    var second = Task.Run(() => coordinator.Submit(new RunDocument { WorkflowId = workflow.Id }, Execute));
    Task.WaitAll(first, second);
    var runs = store.ListRuns();
    return max == 1 && runs.Count == 2 && runs.All(run => run.Status == RunStatus.Completed);
}

static bool MigrationPreservesWorkflow()
{
    var root = Path.Combine(Temp(), "data");
    Directory.CreateDirectory(Path.Combine(root, "workflows"));
    var id = "legacy";
    File.WriteAllText(Path.Combine(root, "workflows", id + ".json"), "{\"id\":\"legacy\",\"name\":\"Old\",\"nodes\":[],\"edges\":[]}");
    File.WriteAllText(Path.Combine(root, "schema.version"), "0");
    var store = new DocumentStore(root);
    var loaded = store.LoadWorkflow(id);
    return Migrations.ReadVersion(root) == 1 && loaded != null && loaded.Name == "Old" && loaded.SchemaVersion == 1;
}

static bool SecretsStayOutOfExports()
{
    var root = Path.Combine(Temp(), "data");
    var store = new DocumentStore(root);
    var secrets = new MemorySecretStore();
    secrets.Save("openai", "super-secret-value");
    var workflow = new WorkflowDocument { Description = "uses super-secret-value" };
    var node = Node(workflow, NodeTypes.SetVariable);
    node.Config["value"] = "sk-abcdefghijklmnop";
    var exported = WorkflowExport.ToJson(workflow, secrets.Values());
    var settings = WorkflowExport.SettingsJson(store.LoadSettings());
    DiagnosticLog.Append(root, "provider said super-secret-value and sk-abcdefghijklmnop", secrets.Values());
    var log = File.ReadAllText(Path.Combine(root, "diagnostic.log"));
    return !exported.Contains("super-secret-value", StringComparison.Ordinal)
        && !exported.Contains("sk-abcdefghijklmnop", StringComparison.Ordinal)
        && !settings.Contains("super-secret-value", StringComparison.Ordinal)
        && !log.Contains("super-secret-value", StringComparison.Ordinal)
        && !log.Contains("sk-abcdefghijklmnop", StringComparison.Ordinal)
        && log.Contains("[redacted]", StringComparison.Ordinal);
}

static async Task<bool> ProviderFailures()
{
    var handler = new StubHandler();
    var client = new HttpClient(handler);
    var secrets = new MemorySecretStore();
    secrets.Save("openai", "sk-testkeyvalue99");
    secrets.Save("anthropic", "anthropic-test-key");
    secrets.Save("gemini", "gemini-test-key");
    var router = new AiRouter(secrets, _ => client);
    var calls = 0;
    handler.Handle = request =>
    {
        calls++;
        var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        handler.Bodies.Add(body);
        if (request.RequestUri!.Host.Contains("openai") && body.Contains("rate", StringComparison.Ordinal))
        {
            if (calls < 3)
                return new HttpResponseMessage((HttpStatusCode)429);
            return JsonResponse("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}");
        }
        if (request.RequestUri.Host.Contains("openai") && body.Contains("auth", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (request.RequestUri.Host.Contains("openai") && body.Contains("badjson", StringComparison.Ordinal))
            return JsonResponse("{\"nope\":true}");
        if (request.RequestUri.Host.Contains("anthropic"))
            return JsonResponse("{\"content\":[{\"text\":\"ant\"}]}");
        return JsonResponse("{\"choices\":[{\"message\":{\"content\":\"ok\"}}]}");
    };

    var rate = await router.GenerateAsync(Request("openai", "rate-please"), CancellationToken.None);
    var rateCalls = calls;
    AiException? auth = null;
    var beforeAuth = calls;
    try
    {
        await router.GenerateAsync(Request("openai", "auth-please"), CancellationToken.None);
    }
    catch (AiAuthenticationException ex)
    {
        auth = ex;
    }
    var authCalls = calls - beforeAuth;
    AiException? malformed = null;
    try
    {
        await router.GenerateAsync(Request("openai", "badjson marker", schema: "{}"), CancellationToken.None);
    }
    catch (AiMalformedException ex)
    {
        malformed = ex;
    }
    AiException? budget = null;
    var beforeBudget = handler.Bodies.Count;
    try
    {
        await router.GenerateAsync(new GenerateRequest
        {
            Provider = "openai",
            Model = "m",
            Messages = [new AiMessage { Content = new string('x', 4000) }],
            BudgetUsd = 0m,
            MaxRetries = 0
        }, CancellationToken.None);
    }
    catch (AiBudgetException ex)
    {
        budget = ex;
    }
    var budgetSentNothing = handler.Bodies.Count == beforeBudget;
    handler.Bodies.Clear();
    await router.GenerateAsync(Request("anthropic", "hello"), CancellationToken.None);
    var anthropicBody = handler.Bodies[0];
    handler.Bodies.Clear();
    await router.GenerateAsync(Request("openai", "schema please", schema: "{\"type\":\"object\"}"), CancellationToken.None);
    var openAiBody = handler.Bodies[0];
    AiException? remote = null;
    try
    {
        await router.GenerateAsync(new GenerateRequest
        {
            Provider = "ollama",
            Model = "m",
            Messages = [new AiMessage { Content = "hi" }],
            OllamaBase = "http://example.com:11434",
            BudgetUsd = 1
        }, CancellationToken.None);
    }
    catch (AiException ex) when (ex is not AiNetworkException)
    {
        remote = ex;
    }
    return remote != null
        && rate.Text == "ok"
        && rateCalls >= 3
        && auth != null
        && authCalls == 1
        && malformed != null
        && budget != null
        && budgetSentNothing
        && !anthropicBody.Contains("response_format", StringComparison.Ordinal)
        && openAiBody.Contains("response_format", StringComparison.Ordinal)
        && !auth.Message.Contains("sk-testkeyvalue99", StringComparison.Ordinal);
}

static async Task<bool> LicenseActivation()
{
    var path = Path.Combine(Temp(), "license.dat");
    var transport = new FakeLicenseTransport();
    var service = new LicenseService(path, new IdentityProtector(), transport, "flow-automatico");
    transport.Body = "{\"success\":true,\"purchase\":{\"sale_id\":\"sale1\",\"refunded\":false,\"chargebacked\":false}}";
    var active = await service.ActivateAsync("RECEIPT-KEY-1234", CancellationToken.None);
    var saved = service.Read();
    transport.Body = "{\"success\":true,\"purchase\":{\"sale_id\":\"sale1\",\"refunded\":true}}";
    var refunded = await service.ActivateAsync("RECEIPT-KEY-1234", CancellationToken.None);
    var gone = service.Read() == null;
    transport.Throw = true;
    transport.Body = "{\"success\":true,\"purchase\":{\"sale_id\":\"sale2\",\"refunded\":false}}";
    await service.ActivateAsync("OTHER-KEY-123456", CancellationToken.None);
    File.WriteAllBytes(path, new IdentityProtector().Protect(JsonSerializer.SerializeToUtf8Bytes(new LicenseRecord
    {
        ProductId = "flow-automatico",
        LicenseKey = "OFFLINE-KEY-1234",
        SaleId = "sale3"
    }, JsonOptions.File)));
    var offline = await service.CheckStartupAsync(CancellationToken.None);
    var form = transport.LastForm ?? "";
    return active.Active && saved?.SaleId == "sale1" && !refunded.Active && gone
        && offline.Active && !offline.ConfirmedOnline
        && form.Contains("increment_uses_count=false", StringComparison.Ordinal)
        && !form.Contains("seller", StringComparison.OrdinalIgnoreCase);
}

static bool DpapiRoundTrip()
{
    var protector = new DpapiProtector();
    var plain = Encoding.UTF8.GetBytes("license-secret");
    var protectedBytes = protector.Protect(plain);
    var round = protector.Unprotect(protectedBytes);
    return !protectedBytes.AsSpan().SequenceEqual(plain) && Encoding.UTF8.GetString(round) == "license-secret";
}

static async Task<bool> UpdateCases()
{
    var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var manifestUri = new Uri("https://updates.example.test/manifest.json");
    var signatureUri = new Uri("https://updates.example.test/manifest.sig");
    var packageUri = new Uri("https://updates.example.test/package.zip");
    var install = Path.Combine(Temp(), "app");
    Directory.CreateDirectory(install);
    File.WriteAllText(Path.Combine(install, "marker.txt"), "old");

    bool Unchanged() => File.ReadAllText(Path.Combine(install, "marker.txt")) == "old";

    var currentPackage = ZipOf(("marker.txt", "old"));
    var current = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.0", currentPackage, "win-x64", true, _ => true, false);
    var currentOk = current.Status == "Current" && Unchanged();

    var offline = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", null, "win-x64", true, _ => true, missing: true);
    var offlineOk = offline.Status == "Offline" && Unchanged();

    var badSig = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => true, badSignature: true);
    var badSigOk = badSig.Status == "Rejected" && Unchanged();

    var corrupt = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => true, corrupt: true);
    var corruptOk = corrupt.Status == "Rejected" && Unchanged();

    var interrupted = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => true, interrupt: true);
    var interruptedOk = interrupted.Status == "Failed" && Unchanged();

    var incompatible = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-arm64", true, _ => true, false);
    var incompatibleOk = incompatible.Status == "Rejected" && Unchanged();

    var older = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "0.9.0", ZipOf(("marker.txt", "old2")), "win-x64", true, _ => true, false);
    var olderOk = older.Status == "Rejected" && Unchanged();

    var hashMismatch = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => true, wrongHash: true);
    var hashOk = hashMismatch.Status == "Rejected" && Unchanged();

    var rollback = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => false, false);
    var rollbackOk = rollback.Status == "RolledBack" && Unchanged();

    var installed = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.0", "1.0.1", ZipOf(("marker.txt", "new")), "win-x64", true, _ => true, false);
    var installedOk = installed.Status == "Installed" && File.ReadAllText(Path.Combine(install, "marker.txt")) == "new";
    File.WriteAllText(Path.Combine(install, "marker.txt"), "new");
    var already = await RunUpdate(key, manifestUri, signatureUri, packageUri, install, "1.0.1", "1.0.1", ZipOf(("marker.txt", "other")), "win-x64", true, _ => true, false);
    var alreadyOk = already.Status == "Current" && File.ReadAllText(Path.Combine(install, "marker.txt")) == "new";
    return currentOk && offlineOk && badSigOk && corruptOk && interruptedOk && incompatibleOk && olderOk && hashOk && rollbackOk && installedOk && alreadyOk;
}

static async Task<UpdateCheckResult> RunUpdate(
    ECDsa key,
    Uri manifestUri,
    Uri signatureUri,
    Uri packageUri,
    string install,
    string current,
    string offered,
    byte[]? package,
    string platform,
    bool allowApply,
    Func<string, bool> probe,
    bool missing = false,
    bool badSignature = false,
    bool corrupt = false,
    bool interrupt = false,
    bool wrongHash = false)
{
    var manifest = new UpdateManifest
    {
        Product = ProductInfo.Name,
        Version = offered,
        Platform = platform,
        Url = packageUri.AbsoluteUri,
        Sha256 = wrongHash ? "00" : package == null ? "00" : Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(),
        Notes = "test"
    };
    var bytes = corrupt ? Encoding.UTF8.GetBytes("{{{") : JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions.File);
    var signature = UpdateSignature.Sign(bytes, key);
    if (badSignature)
        signature[0] ^= 0xFF;
    var map = new MapTransport();
    if (!missing)
    {
        map.Map[manifestUri.AbsoluteUri] = bytes;
        map.Map[signatureUri.AbsoluteUri] = signature;
    }
    if (interrupt)
        map.ThrowFor = packageUri.AbsoluteUri;
    else if (package != null)
        map.Map[packageUri.AbsoluteUri] = package;
    var service = new UpdateService(map, new ZipUpdateApplier(probe));
    return await service.CheckAsync(current, install, allowApply, key, manifestUri, signatureUri, CancellationToken.None);
}

static bool InstallLeavesUserData()
{
    var root = Temp();
    Directory.CreateDirectory(Path.Combine(root, "app"));
    Directory.CreateDirectory(Path.Combine(root, "data"));
    File.WriteAllText(Path.Combine(root, "app", "FlowAutomatico.exe"), "bin");
    File.WriteAllText(Path.Combine(root, "data", "workflows.txt"), "keep");
    File.WriteAllText(Path.Combine(root, "license.dat"), "keep");
    InstallLayout.RemoveProgramFiles(root);
    return !Directory.Exists(Path.Combine(root, "app"))
        && File.ReadAllText(Path.Combine(root, "data", "workflows.txt")) == "keep"
        && File.ReadAllText(Path.Combine(root, "license.dat")) == "keep";
}

static bool CredentialRoundTrip()
{
    var store = new WindowsCredentialStore();
    var name = "test-" + Guid.NewGuid().ToString("n");
    try
    {
        store.Save(name, "secret-value");
        var loaded = store.Load(name);
        store.Delete(name);
        return loaded == "secret-value" && store.Load(name) == null;
    }
    catch (InvalidOperationException)
    {
        return false;
    }
}

static bool TriggerRegistrationIsLocal()
{
    var store = new DocumentStore(Path.Combine(Temp(), "data"));
    var workflow = new WorkflowDocument { ScheduleTime = "09:30" };
    store.SaveWorkflow(workflow);
    var registrar = new MemoryTriggerRegistrar();
    TriggerSetup.Apply(store, registrar, @"C:\App\FlowAutomatico.exe");
    return registrar.Calls.Contains("remove")
        && registrar.Calls.Any(c => c.StartsWith("host ", StringComparison.Ordinal))
        && registrar.Calls.Any(c => c.Contains(workflow.Id, StringComparison.Ordinal) && c.Contains("09:30", StringComparison.Ordinal));
}

static async Task<bool> UndoStaysOnTheSelectedWorkflow()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    Directory.CreateDirectory(allowed);
    var first = Path.Combine(allowed, "a.txt");
    var second = Path.Combine(allowed, "b.txt");
    File.WriteAllText(first, "aaa");
    File.WriteAllText(second, "bbb");
    var store = new DocumentStore(Path.Combine(root, "data"));
    var engine = new WorkflowEngine(store, new DiskWorkflowFiles(Path.Combine(store.Root, "backups")), new FakeAi());

    async Task<string> Delete(string path)
    {
        var workflow = Workflow(allowed);
        var start = Node(workflow, NodeTypes.ManualStart);
        var delete = Node(workflow, NodeTypes.DeleteFile);
        delete.Config["path"] = path;
        workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = delete.Id });
        store.SaveWorkflow(workflow);
        var run = new RunDocument { WorkflowId = workflow.Id, StartMode = "manual" };
        store.SaveRun(run);
        store.SaveApproval(new ApprovalRecord { RunId = run.Id, NodeId = delete.Id, Granted = true, Source = "review-screen" });
        var outcome = await engine.ExecuteAsync(workflow, run, CancellationToken.None);
        return outcome.Status == RunStatus.Completed ? workflow.Id : "";
    }

    var firstId = await Delete(first);
    await Task.Delay(30);
    var secondId = await Delete(second);
    return firstId.Length > 0
        && secondId.Length > 0
        && firstId != secondId
        && engine.UndoLatest(firstId)
        && File.ReadAllText(first) == "aaa"
        && !File.Exists(second);
}

static bool FolderEventIgnoresChangedAndOutsidePath()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    var inbox = Path.Combine(allowed, "inbox");
    Directory.CreateDirectory(inbox);
    var workflow = Workflow(allowed);
    workflow.FolderTriggerPath = inbox;
    var inside = Path.Combine(inbox, "a.txt");
    File.WriteAllText(inside, "hi");
    var outside = Path.Combine(root, "other.txt");
    File.WriteAllText(outside, "no");
    return FolderEvents.Accepts(WatcherChangeTypes.Created, workflow, inside)
        && !FolderEvents.Accepts(WatcherChangeTypes.Changed, workflow, inside)
        && !FolderEvents.Accepts(WatcherChangeTypes.Created, workflow, outside);
}

static bool JunctionOutsideAllowedRootIsRejected()
{
    var root = Temp();
    var allowed = Path.Combine(root, "allowed");
    var secret = Path.Combine(root, "secret");
    Directory.CreateDirectory(allowed);
    Directory.CreateDirectory(secret);
    File.WriteAllText(Path.Combine(secret, "note.txt"), "secret");
    var link = Path.Combine(allowed, "link");
    if (!CreateJunction(link, secret))
        return false;
    var local = Path.Combine(allowed, "local.txt");
    File.WriteAllText(local, "ok");
    var escaped = !PathSandbox.TryResolve(Path.Combine(link, "note.txt"), [allowed], out _, out _);
    var kept = PathSandbox.TryResolve(local, [allowed], out var full, out _) && File.ReadAllText(full) == "ok";
    return escaped && kept;
}

static bool CreateJunction(string link, string target)
{
    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
    {
        FileName = "cmd.exe",
        Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
        CreateNoWindow = true,
        UseShellExecute = false
    });
    if (process == null || !process.WaitForExit(5000))
        return false;
    return process.ExitCode == 0 && Directory.Exists(link);
}

static bool FolderTriggerRejectsOutsidePath()
{
    var workflow = new WorkflowDocument
    {
        AllowedRoots = [@"C:\allowed"],
        FolderTriggerPath = @"C:\allowed\inbox"
    };
    return FolderEvents.ShouldStart(workflow, @"C:\allowed\inbox\a.txt")
        && !FolderEvents.ShouldStart(workflow, @"C:\allowed\..\Windows\a.txt")
        && !FolderEvents.ShouldStart(workflow, @"D:\other\a.txt");
}

static bool CrashFileRecordsTheFailure()
{
    var root = Path.Combine(Temp(), "data");
    Directory.CreateDirectory(root);
    CrashLog.Use(root);
    CrashLog.Role = "studio";
    CrashLog.SetSecrets(["super-secret-value"]);
    CrashLog.SetContext("workflow-1", "run-1", "node-1");
    CrashLog.Trace("license check");
    string dialog;
    try
    {
        CrashProbe.Throw("super-secret-value");
        return false;
    }
    catch (Exception ex)
    {
        dialog = CrashLog.Fail("write file", ex);
    }

    var directory = Path.Combine(root, "crashes");
    var files = Directory.GetFiles(directory, "crash-*.json");
    if (files.Length != 1)
        return false;
    var text = File.ReadAllText(files[0]);
    var session = File.ReadAllText(Path.Combine(directory, "session.log"));
    return dialog.Contains(files[0], StringComparison.Ordinal)
        && text.Contains("\"cause\": \"disk\"", StringComparison.Ordinal)
        && text.Contains("write file", StringComparison.Ordinal)
        && text.Contains("IOException", StringComparison.Ordinal)
        && text.Contains("CrashProbe.Throw", StringComparison.Ordinal)
        && text.Contains(".cs:line", StringComparison.Ordinal)
        && text.Contains("[redacted]", StringComparison.Ordinal)
        && text.Contains("workflow-1", StringComparison.Ordinal)
        && text.Contains("run-1", StringComparison.Ordinal)
        && text.Contains("node-1", StringComparison.Ordinal)
        && text.Contains(ProductInfo.Version, StringComparison.Ordinal)
        && text.Contains("studio", StringComparison.Ordinal)
        && text.Contains("license check", StringComparison.Ordinal)
        && !text.Contains("super-secret-value", StringComparison.Ordinal)
        && !text.Contains("sk-abcdefghijklmnop", StringComparison.Ordinal)
        && session.Contains("license check", StringComparison.Ordinal)
        && session.Contains("FAIL write file disk", StringComparison.Ordinal)
        && !session.Contains("super-secret-value", StringComparison.Ordinal);
}

static bool PinnedKeyMatchesPrivateKey()
{
    var path = FindSecrets();
    if (path == null)
        return false;
    using var privateKey = ECDsa.Create();
    privateKey.ImportFromPem(File.ReadAllText(path));
    using var publicKey = UpdateSignature.LoadPublic(ProductInfo.PinnedPublicKeyPem);
    var data = Encoding.UTF8.GetBytes("flow-automatico");
    return UpdateSignature.Verify(data, UpdateSignature.Sign(data, privateKey), publicKey);
}

static string? FindSecrets()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        var candidate = Path.Combine(dir.FullName, ".secrets", "update-signing.pem");
        if (File.Exists(candidate))
            return candidate;
        dir = dir.Parent;
    }
    return null;
}

static WorkflowDocument Workflow(string root)
{
    var workflow = new WorkflowDocument();
    workflow.AllowedRoots.Add(root);
    return workflow;
}

static NodeRecord Node(WorkflowDocument workflow, string type)
{
    var node = new NodeRecord { Type = type, X = 40, Y = 40 + workflow.Nodes.Count * 90 };
    workflow.Nodes.Add(node);
    return node;
}

static string Temp()
{
    var path = Path.Combine(Path.GetTempPath(), "flow-automatico-tests", Guid.NewGuid().ToString("n"));
    Directory.CreateDirectory(path);
    return path;
}

static GenerateRequest Request(string provider, string content, string? schema = null) => new()
{
    Provider = provider,
    Model = "m",
    Messages = [new AiMessage { Content = content }],
    SchemaJson = schema,
    BudgetUsd = 5m,
    MaxRetries = 2,
    TimeoutSeconds = 5
};

static HttpResponseMessage JsonResponse(string json)
{
    var response = new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };
    return response;
}

static byte[] ZipOf(params (string Name, string Content)[] files)
{
    var directory = Temp();
    foreach (var file in files)
        File.WriteAllText(Path.Combine(directory, file.Name), file.Content);
    var zip = Path.Combine(Temp(), "package.zip");
    System.IO.Compression.ZipFile.CreateFromDirectory(directory, zip);
    return File.ReadAllBytes(zip);
}

static class CrashProbe
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static void Throw(string secret) =>
        throw new IOException("disk full while writing " + secret + " and sk-abcdefghijklmnop");
}

sealed class FakeAi : IAiClient
{
    public Func<GenerateRequest, GenerateResult> Handle { get; set; } = _ => new GenerateResult { Text = "{}" };
    public Task<GenerateResult> GenerateAsync(GenerateRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Handle(request));
}

sealed class DiskFullFiles : IWorkflowFiles
{
    readonly IWorkflowFiles _inner;
    public DiskFullFiles(IWorkflowFiles inner) => _inner = inner;
    public bool Exists(string fullPath) => _inner.Exists(fullPath);
    public byte[] Read(string fullPath) => _inner.Read(fullPath);
    public IReadOnlyList<string> List(string fullPath) => _inner.List(fullPath);
    public void Write(string fullPath, byte[] data) => throw new IOException("disk full");
    public void Copy(string from, string to, bool overwrite) => _inner.Copy(from, to, overwrite);
    public void Move(string from, string to) => _inner.Move(from, to);
    public void Delete(string fullPath) => _inner.Delete(fullPath);
    public void CreateBackup(string fullPath, string undoToken) => _inner.CreateBackup(fullPath, undoToken);
    public bool Restore(string undoToken) => _inner.Restore(undoToken);
}

sealed class StubHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage> Handle { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);
    public List<string> Bodies { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Handle(request));
}

sealed class MapTransport : IUpdateTransport
{
    public Dictionary<string, byte[]> Map { get; } = [];
    public string? ThrowFor { get; set; }
    public Task<byte[]?> GetAsync(Uri url, CancellationToken cancellationToken)
    {
        if (ThrowFor != null && url.AbsoluteUri == ThrowFor)
            throw new IOException("connection reset");
        return Task.FromResult(Map.TryGetValue(url.AbsoluteUri, out var value) ? value : null);
    }
}

sealed class FakeLicenseTransport : ILicenseTransport
{
    public string Body { get; set; } = "";
    public bool Throw { get; set; }
    public string? LastForm { get; private set; }
    public Task<string> PostAsync(string url, string form, CancellationToken cancellationToken)
    {
        LastForm = form;
        if (Throw)
            throw new HttpRequestException("offline");
        if (!url.StartsWith("https://api.gumroad.com/", StringComparison.Ordinal))
            throw new InvalidOperationException(url);
        return Task.FromResult(Body);
    }
}

static class Report
{
    public static int Failed;
    public static void Check(bool condition, string name)
    {
        Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
        if (!condition)
            Failed++;
    }
}
