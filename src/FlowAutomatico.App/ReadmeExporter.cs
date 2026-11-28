using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FlowAutomatico;

public static class ReadmeExporter
{
    public static void Export(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var root = Path.Combine(Path.GetTempPath(), "flow-automatico-readme");
        if (Directory.Exists(root))
            Directory.Delete(root, true);
        var allowed = Path.Combine(root, "Inbox");
        Directory.CreateDirectory(allowed);
        File.WriteAllText(Path.Combine(allowed, "notes.txt"), "Customer: Ada\nTotal: 42");
        var store = new DocumentStore(Path.Combine(root, "data"));
        store.SaveSettings(new SettingsDocument { Provider = "ollama", Model = "llama3.2", OllamaBase = "http://127.0.0.1:11434" });
        var workflow = Sample(allowed);
        store.SaveWorkflow(workflow);
        var run = new RunDocument
        {
            WorkflowId = workflow.Id,
            Status = RunStatus.WaitingForApproval,
            PendingSummary = "Send 86 characters to ollama (llama3.2)? Estimated 0.000 USD.",
            WaitingNodeId = workflow.Nodes[^1].Id,
            StartMode = "manual"
        };
        store.SaveRun(run);

        var shots = new List<(string Title, byte[] Jpeg, int Width, int Height)>();
        var main = new MainWindow(store, "Flow Automatico is up to date.");
        main.ShowSample(workflow);
        var mainShot = Shoot(main, 1280, 800);
        shots.Add(("The workflow canvas", mainShot.Bytes, mainShot.Width, mainShot.Height));

        var describe = new DescribeWindow(store);
        describe.Prefill("Read notes.txt, extract the customer name, and write a summary into summary.txt in the same folder.");
        var describeShot = Shoot(describe, 760, 640);
        shots.Add(("Describe a task before anything is sent", describeShot.Bytes, describeShot.Width, describeShot.Height));

        var review = new ReviewWindow(store, run);
        var reviewShot = Shoot(review, 680, 460);
        shots.Add(("Approve a step before it runs", reviewShot.Bytes, reviewShot.Width, reviewShot.Height));

        var settings = new SettingsWindow(store, new MemorySecretStore());
        var settingsShot = Shoot(settings, 640, 680);
        shots.Add(("Choose a local model or your own API key", settingsShot.Bytes, settingsShot.Width, settingsShot.Height));

        var license = new LicenseWindow(null, "Enter the license key from your Gumroad receipt.");
        var licenseShot = Shoot(license, 640, 460);
        shots.Add(("Activate with the license key on your receipt", licenseShot.Bytes, licenseShot.Width, licenseShot.Height));

        WriteCovers(outputDirectory, mainShot.Bytes);
        var pdf = new PdfDocument();
        pdf.AddPage("Flow Automatico",
        [
            "Describe a workflow. Run it on your own PC.",
            "Flow Automatico is a Windows app for turning a repeated task into a workflow you can inspect, dry-run, and approve. You buy it once for this major version. You connect your own AI account, or you run a local model. The workflow stays on your PC. KC Labs does not host the app or the model.",
            "Three things to know: buy once, use your own AI, keep the workflow on your PC."
        ]);
        pdf.AddPage("What you can automate",
        [
            "The canvas is a typed graph. Steps can start by hand, when a file appears in a folder, or on a daily schedule. They can list, read, copy, move, or write files, compare values, branch, extract text with AI, and wait for your approval.",
            "File steps only touch folders you allow. Delete, move, and overwrite wait for approval and keep a backup you can undo. A dry run lists the changes and writes nothing. The app does not run shell commands.",
            "AI output is untrusted. A folder trigger can start a run, and the run still stops before a send or a destructive step."
        ]);
        pdf.AddPage("Requirements and providers",
        [
            "Windows 11, 64-bit. The installer is per user and does not need an administrator account. Uninstall removes the program and leaves your workflows, backups, and license in place.",
            "Providers: OpenAI, Anthropic, and Gemini over HTTPS, plus Ollama at 127.0.0.1:11434 and LM Studio at 127.0.0.1:1234. A ChatGPT, Claude, or Gemini chat subscription may not include API access. You pay the provider directly. Local models stay on loopback.",
            "There is no telemetry. API keys are stored in Windows Credential Manager. Logs and exported workflows are redacted."
        ]);
        pdf.AddPage("Install and activate",
        [
            "Run Setup.exe. If a Setup.exe.sha256 file is in the same folder, the installer checks it first. It copies the app to your local AppData folder, adds Start menu shortcuts, and registers a per-user Task Scheduler entry for folder triggers.",
            "The first window asks for the license key printed on your Gumroad receipt. Flow Automatico checks that key with Gumroad, then stores an offline license so later launches work without a network. If a later check finds a refund or chargeback, the app locks again. Turn on license keys in the Gumroad product settings or receipt checks cannot succeed.",
            "Windows SmartScreen may warn because this build is not Authenticode signed. Do not disable Windows security to get past that warning."
        ], licenseShot.Bytes, licenseShot.Width, licenseShot.Height);
        foreach (var shot in shots.Take(4))
            pdf.AddPage(shot.Title, ["This is the actual Flow Automatico window."], shot.Jpeg, shot.Width, shot.Height);
        pdf.AddPage("How to use it",
        [
            "1. Open Flow Automatico and create a workflow, or describe the task and generate one after you approve the send.",
            "2. Add the folders the workflow is allowed to touch. Inspect every step and the permissions.",
            "3. Dry-run. Confirm the history shows the intended changes and that your files are unchanged.",
            "4. Run. When a step waits, open Review, read the preview, and approve or reject it.",
            "5. Use Undo for a backed-up file change. Export the workflow as JSON if you want a portable copy. The export does not contain API keys.",
            "Schedules use a daily time such as 09:00. Folder triggers watch one allowed folder. Both are registered in Windows Task Scheduler for your user."
        ]);
        pdf.AddPage("License, updates, and refunds",
        [
            "Version 1.0.0 is a one-time purchase for this major version. It is not a subscription. Optional paid upgrades may be offered later. This purchase does not promise lifetime updates or lifetime support.",
            "On startup the app checks a signed manifest on the public GitHub release channel. A verified newer build is downloaded, checked, and installed, then the app restarts. If you are offline, or the manifest fails its signature or hash, the current build stays and the app tells you the latest version could not be confirmed.",
            "Refunds are handled by the seller through Gumroad. Changelog: 1.0.0 is the first release, with the canvas, file steps, approvals, dry run, undo, local and bring-your-own AI, receipt activation, and signed updates."
        ]);
        pdf.Save(Path.Combine(outputDirectory, "Flow-Automatico-ReadMe.pdf"));
    }

    static WorkflowDocument Sample(string allowed)
    {
        var workflow = new WorkflowDocument
        {
            Name = "Summarize notes",
            AllowedRoots = [allowed],
            Description = "Read a note, extract a name, and write a summary."
        };
        var start = new NodeRecord { Type = NodeTypes.ManualStart, X = 24, Y = 120 };
        var read = new NodeRecord { Type = NodeTypes.ReadFile, X = 200, Y = 120, Config = new Dictionary<string, string> { ["path"] = Path.Combine(allowed, "notes.txt"), ["variable"] = "text" } };
        var extract = new NodeRecord { Type = NodeTypes.AiExtract, X = 376, Y = 120, Config = new Dictionary<string, string> { ["inputVariable"] = "text", ["variable"] = "name", ["prompt"] = "Extract the customer name." } };
        var write = new NodeRecord { Type = NodeTypes.WriteFile, X = 552, Y = 120, Config = new Dictionary<string, string> { ["path"] = Path.Combine(allowed, "summary.txt"), ["content"] = "Customer: {{name}}" } };
        workflow.Nodes.AddRange([start, read, extract, write]);
        workflow.Edges.Add(new EdgeRecord { Source = start.Id, Target = read.Id });
        workflow.Edges.Add(new EdgeRecord { Source = read.Id, Target = extract.Id });
        workflow.Edges.Add(new EdgeRecord { Source = extract.Id, Target = write.Id });
        return workflow;
    }

    static void WriteCovers(string outputDirectory, byte[] uiJpeg)
    {
        SavePng(Compose(1280, 720, uiJpeg), Path.Combine(outputDirectory, "cover-1280x720.png"));
        SavePng(Compose(1080, 1080, uiJpeg), Path.Combine(outputDirectory, "cover-1080x1080.png"));
    }

    static BitmapSource Compose(int width, int height, byte[] uiJpeg)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#101827")),
            Content = Cover(width, height, uiJpeg)
        };
        window.Show();
        window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        window.Close();
        return bitmap;
    }

    static UIElement Cover(int width, int height, byte[] uiJpeg)
    {
        var image = new Image
        {
            Source = BitmapFrame.Create(new MemoryStream(uiJpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad),
            Width = Math.Min(width - 80, 760),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var stack = new StackPanel { Margin = new Thickness(48) };
        stack.Children.Add(new TextBlock { Text = "Flow Automatico", Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.Heavy, FontSize = height > 900 ? 54 : 42 });
        stack.Children.Add(new TextBlock { Text = ProductInfo.Headline, Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2DD4BF")), FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.Bold, FontSize = 22, Margin = new Thickness(0, 8, 0, 18), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(image);
        stack.Children.Add(new TextBlock { Text = "KC Labs", Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8B97AD")), FontSize = 14, Margin = new Thickness(0, 16, 0, 0) });
        return stack;
    }

    static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    static Shot Shoot(Window window, int width, int height)
    {
        window.Width = width;
        window.Height = height;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
        window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new JpegBitmapEncoder { QualityLevel = 86 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        window.Close();
        return new Shot(stream.ToArray(), width, height);
    }

    sealed record Shot(byte[] Bytes, int Width, int Height);
}
