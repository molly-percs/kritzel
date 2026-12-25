using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    private ModelPicker? picker;
    private Popup? pickerPopup;
    private ModelProvider? settingUp;

    private void ClosePicker()
    {
        if (pickerPopup is not null) pickerPopup.IsOpen = false;
        pickerPopup = null;
        picker = null;
    }

    private ModelProvider? ShownProvider() =>
        settingUp ?? (runtime.Settings.Summary.IsOn ? ModelChoices.ProviderOf(runtime.Settings.Summary) : null);

    private static bool NeedsModel(AppSettings settings) =>
        settings.Summary.IsOn && ModelChoices.ProviderOf(settings.Summary) is not null && ModelChoices.Current(settings.Summary) is null;

    /// <summary>
    /// Whether the summary or filter stays on this computer. Holds for a local
    /// Ollama and for a local OpenAI-compatible server alike.
    /// </summary>
    private static bool RunsHere(string backend, SummarySettings summary) => backend switch
    {
        "ollama" => Uri.TryCreate(summary.OllamaBaseUrl, UriKind.Absolute, out var ollama) && KeyRouting.IsLocal(ollama),
        "openai-api" when summary.UsesCompatibleOpenAi =>
            Uri.TryCreate(summary.EffectiveOpenAiBaseUrl, UriKind.Absolute, out var server) && KeyRouting.IsLocal(server),
        _ => false,
    };

    private Grid Model()
    {
        var label = T("Model", "Modell");
        var detail = Ui.Detail("");

        var logoHost = new ContentControl { Focusable = false, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var modelLabel = new TextBlock
        {
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
        }.Brush(TextBlock.ForegroundProperty, Ui.Primary);
        var effortLabel = Ui.Status("", Ui.Secondary);
        effortLabel.Margin = new Thickness(8, 0, 0, 0);
        var chevron = Ui.Symbol("\uE70D");
        (chevron.FontSize, chevron.Width, chevron.Margin, chevron.VerticalAlignment) = (10, 12, new Thickness(10, 0, 0, 0), VerticalAlignment.Center);

        var words = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(logoHost);
        words.Children.Add(modelLabel);
        words.Children.Add(effortLabel);
        var face = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        face.Children.Add(chevron);
        face.Children.Add(words);

        var button = new Button
        {
            Content = face,
            MinWidth = 180,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 6, 10, 6),
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Brand.Button");
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) =>
        {
            if (pickerPopup is { IsOpen: true })
            {
                pickerPopup.IsOpen = false;
                return;
            }
            var created = new ModelPicker(new ModelMenu(this), ShownProvider());
            picker = created;
            if (around.ShowPicker is { } show)
            {
                created.Done += (_, _) => { if (ReferenceEquals(picker, created)) picker = null; };
                show(created);
                return;
            }
            var popup = ModelPicker.At(button, created);
            pickerPopup = popup;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(pickerPopup, popup)) pickerPopup = null;
                if (ReferenceEquals(picker, created)) picker = null;
            };
            popup.IsOpen = true;
        };

        // Wrapped so Ui.Actions does not give every other button on the page this button's width.
        var host = new Grid();
        host.Children.Add(button);
        var row = Ui.Row(Ui.Symbol("\uE8A5"), Ui.Title(label), detail, host);

        refreshers.Add(() =>
        {
            var summary = runtime.Settings.Summary;
            if (!summary.IsOn)
            {
                logoHost.Content = null;
                logoHost.Visibility = Visibility.Collapsed;
                modelLabel.Text = T("Off (default)", "Aus (Standard)");
                effortLabel.Text = "";
                effortLabel.Visibility = Visibility.Collapsed;
            }
            else if (summary.Backend == "auto")
            {
                logoHost.Content = null;
                logoHost.Visibility = Visibility.Collapsed;
                modelLabel.Text = T("Automatic", "Automatisch");
                effortLabel.Text = "";
                effortLabel.Visibility = Visibility.Collapsed;
            }
            else if (runtime.CurrentModel is { } current)
            {
                logoHost.Content = ProviderLogo.For(current.Provider, 16);
                logoHost.Visibility = Visibility.Visible;
                modelLabel.Text = runtime.Models(current.Provider).FirstOrDefault(model => model.Id == current.ModelId)?.Label ?? current.ModelId;
                if (current.Effort is { Length: > 0 } effort)
                {
                    effortLabel.Text = ModelPicker.EffortName(effort);
                    effortLabel.Visibility = Visibility.Visible;
                }
                else
                {
                    effortLabel.Text = "";
                    effortLabel.Visibility = Visibility.Collapsed;
                }
            }
            else if (ModelChoices.ProviderOf(summary) is { } provider)
            {
                logoHost.Content = ProviderLogo.For(provider, 16);
                logoHost.Visibility = Visibility.Visible;
                modelLabel.Text = T("Choose model", "Modell wählen");
                effortLabel.Text = "";
                effortLabel.Visibility = Visibility.Collapsed;
            }
            AutomationProperties.SetHelpText(button, effortLabel.Visibility == Visibility.Visible
                ? $"{modelLabel.Text} ({effortLabel.Text})"
                : modelLabel.Text);

            detail.Text = settingUp is not null
                ? T("Set up access then choose a model", "Zugang einrichten und danach ein Modell wählen")
                : !summary.IsOn
                    ? T("Summaries only: recording and transcripts work without an AI account",
                        "Nur für Zusammenfassungen: Aufnahme und Transkript laufen ohne KI-Konto")
                    : NeedsModel(runtime.Settings)
                        ? T("Choose a model to enable summaries", "Modell wählen für Zusammenfassungen")
                        : summary.Backend == "auto"
                            ? T("First available service: transcript leaves this PC", "Erster verfügbarer Dienst: Transkript verlässt diesen PC")
                            : RunsHere(summary.Backend, summary)
                                ? T("Transcript stays on this PC", "Transkript bleibt auf diesem PC")
                                : T("Transcript leaves this PC", "Transkript verlässt diesen PC");
        });
        return row;
    }

    private FrameworkElement Access()
    {
        var title = T("Access", "Zugang");
        var (control, show) = Ui.Segments(title,
            [("subscription", T("Subscription", "Abo")), ("api-key", T("API key", "API-Schlüssel"))],
            value =>
            {
                if (refreshing || ShownProvider() is not { } provider || provider == ModelProvider.OwnServer) return;
                var access = value == "api-key" ? ModelAccess.ApiKey : ModelAccess.Subscription;
                if (Ui.TryUpdate(Owner, () => runtime.SetAccess(provider, access))) Refresh();
            });
        var line = new DockPanel();
        DockPanel.SetDock(control, Dock.Right);
        line.Children.Add(control);
        line.Children.Add(Ui.Status(title, Ui.Secondary));
        var row = Below(line);
        refreshers.Add(() =>
        {
            var provider = ShownProvider();
            var visible = provider is ModelProvider.ChatGpt or ModelProvider.Claude;
            row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) show(runtime.Access(provider!.Value) == ModelAccess.ApiKey ? "api-key" : "subscription");
        });
        return row;
    }

    private FrameworkElement SummaryServer() => Server("summary.openai_base_url",
        _ => ShownProvider() == ModelProvider.OwnServer,
        settings => ModelChoices.ServerAddress(settings.Summary),
        (settings, address) => ModelChoices.SetServerAddress(settings.Summary, address));

    /// <summary>
    /// Whether the chosen program is here and signed in, with the one next step
    /// if it is not. Only the chosen one is looked for: each look starts a
    /// program or knocks on a server.
    /// </summary>
    private FrameworkElement ServiceState()
    {
        var words = Ui.Status();
        var install = new ContentControl { Margin = new Thickness(10, 0, 0, 0), Focusable = false };
        var signIn = Ui.Button(T("Sign in…", "Anmelden…"), () => { });
        var said = new StackPanel { Orientation = Orientation.Horizontal };
        said.Children.Add(words);
        said.Children.Add(install);
        var row = Below(WithAction(said, signIn));
        string? shown = null;

        async Task ShowAsync(string service)
        {
            words.Text = T("Checking…", "Suche läuft…");
            words.SetResourceReference(TextBlock.ForegroundProperty, Ui.Secondary);
            install.Visibility = signIn.Visibility = Visibility.Collapsed;
            var (good, text) = (false, "");
            if (service == "ollama") (good, text) = await OllamaAsync();
            else
            {
                var status = await CliProbe.ProbeAsync(Tool(service));
                (good, text) = (status.State == CliState.Ready, status.Text);
                if (shown == service) signIn.Visibility = status.State == CliState.SignedOut ? Visibility.Visible : Visibility.Collapsed;
            }
            if (shown != service) return;
            words.Text = text;
            words.SetResourceReference(TextBlock.ForegroundProperty, good ? Ui.Good : Ui.Caution);
            if (good || signIn.Visibility == Visibility.Visible) return;
            install.Content = Ui.Link(T("Install", "Installieren"), service switch
            {
                "claude-cli" => "https://claude.com/product/claude-code",
                "codex-cli" => "https://developers.openai.com/codex/cli/",
                _ => "https://ollama.com/download/windows",
            });
            install.Visibility = Visibility.Visible;
        }

        signIn.Click += async (_, _) =>
        {
            if (shown is not { } service) return;
            signIn.IsEnabled = false;
            words.Text = T("Sign in via browser…", "Anmeldung im Browser…");
            try { await CliProbe.SignInAsync(Tool(service)); }
            finally { signIn.IsEnabled = true; }
            await ShowAsync(service);
        };
        refreshers.Add(() =>
        {
            var service = ShownProvider() switch
            {
                ModelProvider.Claude when runtime.Access(ModelProvider.Claude) == ModelAccess.Subscription => "claude-cli",
                ModelProvider.ChatGpt when runtime.Access(ModelProvider.ChatGpt) == ModelAccess.Subscription => "codex-cli",
                ModelProvider.OwnServer when ModelChoices.UsesOllama(runtime.Settings.Summary) => "ollama",
                _ => null,
            };
            row.Visibility = service is null ? Visibility.Collapsed : Visibility.Visible;
            if (service == shown) return;
            shown = service;
            if (service is not null) _ = ShowAsync(service);
        });
        return row;
    }

    private static string Tool(string service) => service == "codex-cli" ? "codex" : "claude";

    private async Task<(bool Good, string Text)> OllamaAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var response = await runtime.Http.GetAsync(runtime.Settings.Summary.OllamaBaseUrl.TrimEnd('/') + "/api/tags", timeout.Token);
            return (response.IsSuccessStatusCode, T("Running", "Aktiv"));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            return (false, T("Not reachable", "Nicht erreichbar"));
        }
    }

    private FrameworkElement SummaryKey()
    {
        var key = new KeyField(this);
        var row = Below(key.View);
        refreshers.Add(() =>
        {
            var slot = ShownProvider() switch
            {
                ModelProvider.Claude when runtime.Access(ModelProvider.Claude) == ModelAccess.ApiKey => SecretNames.Anthropic,
                ModelProvider.ChatGpt when runtime.Access(ModelProvider.ChatGpt) == ModelAccess.ApiKey => SecretNames.OpenAi,
                ModelProvider.Gemini => SecretNames.Gemini,
                ModelProvider.OwnServer when !ModelChoices.UsesOllama(runtime.Settings.Summary) => SecretNames.OpenAiCompatible,
                _ => null,
            };
            row.Visibility = slot is null ? Visibility.Collapsed : Visibility.Visible;
            if (slot is null) return;
            key.Show(slot, slot switch
            {
                SecretNames.Anthropic => "https://console.anthropic.com/settings/keys",
                SecretNames.OpenAi => "https://platform.openai.com/api-keys",
                SecretNames.Gemini => "https://aistudio.google.com/apikey",
                _ => null,
            });
        });
        return row;
    }

    private sealed class ModelMenu(SettingsForm form) : IModelMenu
    {
        public IReadOnlyList<CatalogModel> Models(ModelProvider provider) => form.runtime.Models(provider);
        public ModelChoice? Current => form.runtime.CurrentModel;
        public bool Off => !form.runtime.Settings.Summary.IsOn;

        public void Choose(ModelChoice? choice)
        {
            form.settingUp = null;
            if (Ui.TryUpdate(form.Owner, () => form.runtime.ChooseModel(choice))) form.Refresh();
        }

        public IReadOnlyList<FavouriteModel> Favourites => form.runtime.FavouriteModels;

        public void SetFavourite(FavouriteModel model, bool on) =>
            Ui.TryUpdate(form.Owner, () => form.runtime.SetFavourite(model, on));

        public void SetUp(ModelProvider provider)
        {
            form.settingUp = provider;
            form.Refresh();
        }
    }
}
