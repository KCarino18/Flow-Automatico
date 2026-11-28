using System.Windows;

namespace FlowAutomatico;

public partial class DescribeWindow : Window
{
    readonly DocumentStore _store;
    public WorkflowDocument? Planned { get; private set; }

    public DescribeWindow(DocumentStore store)
    {
        InitializeComponent();
        _store = store;
        var settings = _store.LoadSettings();
        var caps = ProviderCatalog.Describe(settings.Provider);
        Notice.Text = settings.Provider + " / " + (string.IsNullOrWhiteSpace(settings.Model) ? "(model not set)" : settings.Model) + ". " + caps.Notice;
        UpdatePreview();
    }

    public void Prefill(string task) => TaskBox.Text = task;

    void TaskBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePreview();

    void UpdatePreview()
    {
        if (Scope == null || Cost == null)
            return;
        var settings = _store.LoadSettings();
        var prompt = Planner.BuildPrompt(TaskBox.Text);
        Scope.Text = prompt;
        Cost.Text = "Estimated cost: " + CostEstimate.Usd(settings.Provider, prompt.Length).ToString("0.000") + " USD. This is an estimate, not a quote. Budget: " + settings.BudgetUsd.ToString("0.00") + " USD.";
    }

    async void Generate_Click(object sender, RoutedEventArgs e)
    {
        var settings = _store.LoadSettings();
        if (string.IsNullOrWhiteSpace(settings.Model) && !ProviderCatalog.Describe(settings.Provider).Local)
        {
            Error.Text = "Set a model in Settings first.";
            return;
        }
        Error.Text = "Sending the text above...";
        var secrets = new WindowsCredentialStore();
        CrashLog.SetSecrets(secrets.Values());
        try
        {
            var router = new AiRouter(secrets);
            var result = await router.GenerateAsync(new GenerateRequest
            {
                Provider = settings.Provider,
                Model = settings.Model,
                Messages = [new AiMessage { Content = Scope.Text }],
                BudgetUsd = settings.BudgetUsd,
                TimeoutSeconds = settings.TimeoutSeconds,
                MaxRetries = settings.MaxRetries,
                OllamaBase = settings.OllamaBase,
                LmStudioBase = settings.LmStudioBase
            }, CancellationToken.None);
            var json = result.Text;
            var start = json.IndexOf('{');
            var end = json.LastIndexOf('}');
            if (start >= 0 && end > start)
                json = json[start..(end + 1)];
            Planned = Planner.Parse(json);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("provider call", ex);
            Error.Text = Redaction.Redact(ex.Message, secrets.Values());
            if (!string.IsNullOrWhiteSpace(line))
                Error.Text += Environment.NewLine + line;
        }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
