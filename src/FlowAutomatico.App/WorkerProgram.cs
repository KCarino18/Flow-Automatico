namespace FlowAutomatico;

public static class WorkerProgram
{
    public static int Run(string[] args)
    {
        var store = new DocumentStore(AppPaths.DataDirectory);
        var files = new DiskWorkflowFiles(Path.Combine(store.Root, "backups"));
        var secrets = new WindowsCredentialStore();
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
        var watchers = new List<FileSystemWatcher>();
        void Refresh()
        {
            foreach (var watcher in watchers)
                watcher.Dispose();
            watchers.Clear();
            foreach (var workflow in store.ListWorkflows())
            {
                if (string.IsNullOrWhiteSpace(workflow.FolderTriggerPath) || !Directory.Exists(workflow.FolderTriggerPath))
                    continue;
                var watcher = new FileSystemWatcher(workflow.FolderTriggerPath)
                {
                    EnableRaisingEvents = true,
                    IncludeSubdirectories = false
                };
                var id = workflow.Id;
                FileSystemEventHandler handler = (_, eventArgs) => ExecuteNew(store, engine, id, "folder", eventArgs.FullPath);
                watcher.Created += handler;
                watcher.Changed += handler;
                watchers.Add(watcher);
            }
        }

        Refresh();
        while (!File.Exists(stop))
        {
            Thread.Sleep(1000);
            Refresh();
        }
        foreach (var watcher in watchers)
            watcher.Dispose();
    }
}
