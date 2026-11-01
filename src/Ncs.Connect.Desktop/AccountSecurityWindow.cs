using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

public sealed class AccountSecurityWindow : Window
{
    private sealed record FactorItem(MfaFactor Value, string Label);
    private readonly IMfaSession _session;
    private readonly bool _required;
    private readonly CancellationTokenSource _stop = new();
    private readonly StackPanel _actions = new();
    private readonly ComboBox _factors = new() { MinHeight = 38, DisplayMemberPath = "Label" };
    private readonly TextBlock _level = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly TextBox _secret = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
    private readonly TextBox _code = new() { MaxLength = 6, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _setup = new();
    private readonly Button _enroll, _verify, _discard;
    private MfaStatus? _status;
    private Guid? _setupFactor;
    private bool _busy, _closed;

    public AccountSecurityWindow(IMfaSession session, bool requireVerification = false, bool allowFactorManagement = true)
    {
        _session = session; _required = requireVerification;
        Title = Locale.T("AccountSecurity"); KeyUi.Size(this, 710, 720);
        var layout = new Grid { Margin = new Thickness(22) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = Title, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(KeyUi.Text(!allowFactorManagement ? "RecoveryMfaHelp" : _required ? "MfaAdminHelp" : "MfaHelp", true));
        body.Children.Add(_level);
        _actions.Children.Add(KeyUi.Button("Refresh", async (_, _) => await RunAsync(RefreshAsync)));
        KeyUi.Field(_actions, "MfaFactor", _factors);
        _enroll = KeyUi.Button("MfaSetUp", async (_, _) => await RunAsync(EnrollAsync));
        _actions.Children.Add(_enroll);
        _setup.Children.Add(KeyUi.Text("MfaManualSetup"));
        KeyUi.Field(_setup, "MfaSecret", _secret);
        _setup.Children.Add(KeyUi.Text("MfaSecretHelp", true));
        _setup.Visibility = Visibility.Collapsed; _actions.Children.Add(_setup);
        KeyUi.Field(_actions, "MfaCode", _code);
        _verify = KeyUi.Button("MfaVerify", async (_, _) => await RunAsync(VerifyAsync));
        _actions.Children.Add(_verify);
        _discard = KeyUi.Button("MfaDiscard", async (_, _) => await RunAsync(DiscardAsync));
        _actions.Children.Add(_discard);
        if (!allowFactorManagement) { _enroll.Visibility = Visibility.Collapsed; _discard.Visibility = Visibility.Collapsed; }
        _actions.Children.Add(KeyUi.Text("MfaRecoveryHelp", true));
        body.Children.Add(_actions);
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(_message);
        var close = KeyUi.Button("Close", (_, _) => Close()); close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right; footer.Children.Add(close);
        Grid.SetRow(footer, 1); layout.Children.Add(footer); Content = layout;
        _factors.SelectionChanged += (_, _) => { _code.Clear(); UpdateActions(); };
        _code.KeyDown += async (_, e) => { if (e.Key == Key.Enter && !_busy) { e.Handled = true; await RunAsync(VerifyAsync); } };
        Loaded += async (_, _) => await RunAsync(RefreshAsync);
        Closed += (_, _) => { _closed = true; _stop.Cancel(); ClearSetup(); _code.Clear(); _factors.ItemsSource = null; _status = null; };
        _actions.IsEnabled = false;
    }

    private void ClearSetup() { _secret.Clear(); _setupFactor = null; _setup.Visibility = Visibility.Collapsed; }
    private MfaFactor? Selected => (_factors.SelectedItem as FactorItem)?.Value;
    private void UpdateActions()
    {
        var factor = Selected;
        _enroll.IsEnabled = _status is not null && !_status.HasVerifiedFactor && !_status.Factors.Any(f => f.FactorType == "totp");
        _verify.IsEnabled = factor is not null;
        _discard.IsEnabled = factor?.Status == "unverified";
        _setup.Visibility = _setupFactor is not null && factor?.Id == _setupFactor ? Visibility.Visible : Visibility.Collapsed;
    }
    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true; _actions.IsEnabled = false; _message.Text = Locale.T("Working");
        try { await work(); if (!_closed) _message.Text = Locale.T("Ready"); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) _message.Text = Locale.Error(error); }
        finally { _busy = false; if (!_closed) { _actions.IsEnabled = true; UpdateActions(); } }
    }
    private async Task RefreshAsync()
    {
        var selected = Selected?.Id ?? _setupFactor;
        var status = await _session.MfaStatusAsync(_stop.Token);
        if (_closed) return;
        _status = status;
        if (_setupFactor is { } setup && !status.Factors.Any(f => f.Id == setup && f.Status == "unverified")) ClearSetup();
        var factors = status.Factors.Where(f => f.FactorType == "totp").Select(f => new FactorItem(f,
            (string.IsNullOrWhiteSpace(f.FriendlyName) ? Locale.T("MfaFactor") : f.FriendlyName) + " · " + Locale.T("mfa.factor." + f.Status))).ToArray();
        _factors.ItemsSource = factors;
        _factors.SelectedItem = factors.FirstOrDefault(f => f.Value.Id == selected) ??
            factors.FirstOrDefault(f => f.Value.Status == "verified") ?? factors.FirstOrDefault();
        _level.Text = Locale.T(status.IsAal2 ? "MfaSessionVerified" : status.HasVerifiedFactor ? (factors.Any(f => f.Value.Status == "verified") ? "MfaNeedsCode" : "MfaOtherFactors") : "MfaNotSetUp");
        UpdateActions();
        if (_required && status.IsAal2) DialogResult = true;
    }
    private async Task EnrollAsync()
    {
        var enrollment = await _session.EnrollTotpAsync(_stop.Token);
        if (_closed) return;
        _setupFactor = enrollment.Id; _secret.Text = enrollment.Secret;
        await RefreshAsync();
        _code.Focus();
    }
    private async Task VerifyAsync()
    {
        var factor = Selected ?? throw new ConnectException("MFA_FACTOR_UNAVAILABLE");
        string code = _code.Text.Trim(); _code.Clear();
        if (code.Length != 6 || code.Any(c => !char.IsAsciiDigit(c))) throw new ConnectException("MFA_CODE_INVALID");
        var challenge = await _session.ChallengeTotpAsync(factor.Id, _stop.Token);
        await _session.VerifyTotpAsync(challenge, code, _stop.Token);
        ClearSetup();
        await RefreshAsync();
    }
    private async Task DiscardAsync()
    {
        if (Selected is not { Status: "unverified" } factor) throw new ConnectException("MFA_FACTOR_UNAVAILABLE");
        if (MessageBox.Show(this, Locale.T("MfaDiscardConfirm"), Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _session.RemoveUnverifiedTotpAsync(factor.Id, _stop.Token);
        if (_setupFactor == factor.Id) ClearSetup();
        await RefreshAsync();
    }
}
