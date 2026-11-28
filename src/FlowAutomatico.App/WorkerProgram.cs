namespace FlowAutomatico;

public static class WorkerProgram
{
    public static int Run(string[] args)
    {
        CrashLog.Trace("worker start");
        try
        {
            var store = new DocumentStore(AppPaths.DataDirectory);
            var files = new DiskWorkflowFiles(Path.Combine(store.Root, "backups"));
            var secrets = new WindowsCredentialStore();
            CrashLog.SetSecrets(secrets.Values());
            var engine = new WorkflowEngine(store, files, new AiRouter(secrets), secrets.Values());
            var runId = App.ValueAfter(args, "--run") ?? App.ValueAfter(args, "--resume");
            if (!string.IsNullOrWhiteSpace(runId))
                return ExecuteExisting(store, engine, runId);
            var scheduleId = App.ValueAfter(args, "--schedule");
            if (!string.IsNullOrWhiteSpace(scheduleId))
                return ExecuteNew(store, engine, scheduleId, "schedule", null);
            if (App.Has(args, "--host"))
            {
                RunHost(store, engine);
                return 0;
            }
            return 2;
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("worker start", ex);
            if (!string.IsNullOrWhiteSpace(line))
                System.Windows.MessageBox.Show(line, ProductInfo.Name);
            return 1;
        }
    }

    static int ExecuteExisting(DocumentStore store, WorkflowEngine engine, string runId)
    {
        var run = store.LoadRun(runId);
        if (run == null)
            return 2;
        var workflow = store.LoadWorkflow(run.WorkflowId);
        if (workflow == null)
            return 2;
        engine.ExecuteAsync(workflow, run, CancellationToken.None).GetAwaiter().GetResult();
        return 0;
    }

    static int ExecuteNew(DocumentStore store, WorkflowEngine engine, string workflowId, string mode, string? path)
    {
        var workflow = store.LoadWorkflow(workflowId);
        if (workflow == null)
            return 2;
        var run = new RunDocument
        {
            WorkflowId = workflow.Id,
            WorkflowVersion = workflow.Version,
            StartMode = mode
        };
        if (!string.IsNullOrWhiteSpace(path))
            run.Inputs["path"] = path;
        new TriggerCoordinator(store).Submit(run, item =>
        {
            engine.ExecuteAsync(workflow, item, CancellationToken.None).GetAwaiter().GetResult();
            return item.Status;
        });
        return 0;
    }

    static void RunHost(DocumentStore store, WorkflowEngine engine)
    {
        var stop = Path.Combine(store.Root, "host.stop");
        if (File.Exists(stop))
            File.Delete(stop);
        var watchers = new Dictionary<string, FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);
        void Sync()
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var workflow in store.ListWorkflows())
            {
                if (string.IsNullOrWhiteSpace(workflow.FolderTriggerPath) || !Directory.Exists(workflow.FolderTriggerPath))
                    continue;
                string folder;
                try
                {
                    folder = Path.GetFullPath(workflow.FolderTriggerPath);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var key = workflow.Id + "|" + folder;
                wanted.Add(key);
                if (watchers.ContainsKey(key))
                    continue;
                var watcher = new FileSystemWatcher(folder)
                {
                    EnableRaisingEvents = true,
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName
                };
                var id = workflow.Id;
                FileSystemEventHandler handler = (_, eventArgs) =>
                {
                    try
                    {
                        var current = store.LoadWorkflow(id);
                        if (current == null || !FolderEvents.Accepts(WatcherChangeTypes.Created, current, eventArgs.FullPath))
                            return;
                        ExecuteNew(store, engine, id, "folder", eventArgs.FullPath);
                    }
                    catch (Exception ex)
                    {
                        CrashLog.Fail("folder trigger", ex, store.Root);
                    }
                };
                watcher.Created += handler;
                watchers[key] = watcher;
            }

            foreach (var key in watchers.Keys.Where(key => !wanted.Contains(key)).ToList())
            {
                watchers[key].Dispose();
                watchers.Remove(key);
            }
        }

        Sync();
        while (!File.Exists(stop))
        {
            Thread.Sleep(1000);
            Sync();
        }
        foreach (var watcher in watchers.Values)
            watcher.Dispose();
    }
}
