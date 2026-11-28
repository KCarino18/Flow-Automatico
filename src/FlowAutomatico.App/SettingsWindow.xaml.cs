using System.Windows;

namespace FlowAutomatico;

public partial class SettingsWindow : Window
{
    readonly DocumentStore _store;
    readonly ISecretStore _secrets;

    public SettingsWindow(DocumentStore store) : this(store, new WindowsCredentialStore())
    {
    }

    public SettingsWindow(DocumentStore store, ISecretStore secrets)
    {
        InitializeComponent();
        _store = store;
        _secrets = secrets;
        ProviderBox.ItemsSource = ProviderCatalog.Names;
        var settings = store.LoadSettings();
        ProviderBox.SelectedItem = settings.Provider;
        ModelBox.Text = settings.Model;
        BudgetBox.Text = settings.BudgetUsd.ToString("0.00");
        TimeoutBox.Text = settings.TimeoutSeconds.ToString();
        RetryBox.Text = settings.MaxRetries.ToString();
        OllamaBox.Text = settings.OllamaBase;
        LmBox.Text = settings.LmStudioBase;
        Saved.Text = "A saved key is not shown again. Leave a box empty to keep the current key.";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = _store.LoadSettings();
        settings.Provider = ProviderBox.SelectedItem as string ?? "ollama";
        settings.Model = ModelBox.Text.Trim();
        if (decimal.TryParse(BudgetBox.Text, out var budget))
            settings.BudgetUsd = budget;
        if (int.TryParse(TimeoutBox.Text, out var timeout))
            settings.TimeoutSeconds = Math.Max(1, timeout);
        if (int.TryParse(RetryBox.Text, out var retries))
            settings.MaxRetries = Math.Max(0, retries);
        if (!LocalAddress.TryNormalize(OllamaBox.Text, "http://127.0.0.1:11434", out var ollama)
            || !LocalAddress.TryNormalize(LmBox.Text, "http://127.0.0.1:1234", out var lmStudio))
        {
            Saved.Text = "Ollama and LM Studio stay on this PC. Use 127.0.0.1 or localhost.";
            return;
        }
        settings.OllamaBase = ollama;
        settings.LmStudioBase = lmStudio;
        try
        {
            _store.SaveSettings(settings);
            SaveKey("openai", OpenAiKey.Password);
            SaveKey("anthropic", AnthropicKey.Password);
            SaveKey("gemini", GeminiKey.Password);
            Saved.Text = "Saved. " + ProviderCatalog.Describe(settings.Provider).Notice;
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("save", ex);
            Saved.Text = string.IsNullOrWhiteSpace(line) ? "Settings could not be saved." : line;
        }
    }

    void SaveKey(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        _secrets.Save(name, value.Trim());
    }
}
