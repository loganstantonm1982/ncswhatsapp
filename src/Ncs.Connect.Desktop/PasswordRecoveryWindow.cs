using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

public sealed class PasswordRecoveryWindow : Window
{
    private readonly PasswordRecoveryClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly StackPanel _actions = new();
    private readonly TextBox _email = new();
    private readonly TextBox _code = new() { MaxLength = 10 };
    private readonly PasswordBox _password = new() { MaxLength = 1024 };
    private readonly PasswordBox _confirmation = new() { MaxLength = 1024 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly Button _send, _verify, _change;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy, _closed;
    public string Email => _client.Email.Length > 0 ? _client.Email : _email.Text.Trim();
    public bool PasswordChanged { get; private set; }

    public PasswordRecoveryWindow(PasswordRecoveryClient client, string email)
    {
        _client = client; _email.Text = email;
        Title = Locale.T("ForgotPassword"); KeyUi.Size(this, 660, 740);
        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _actions.Children.Add(new TextBlock { Text = Title, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        _actions.Children.Add(KeyUi.Text("RecoveryHelp", true));
        KeyUi.Field(_actions, "Email", _email);
        _send = KeyUi.Button("RecoverySend", async (_, _) => await RunAsync(SendAsync));
        _actions.Children.Add(_send);
        KeyUi.Field(_actions, "RecoveryEmailCode", _code);
        _verify = KeyUi.Button("RecoveryVerify", async (_, _) => await RunAsync(VerifyAsync));
        _actions.Children.Add(_verify);
        KeyUi.Field(_actions, "RecoveryNewPassword", _password);
        KeyUi.Field(_actions, "RecoveryConfirmPassword", _confirmation);
        _actions.Children.Add(KeyUi.Text("RecoveryPasswordHelp", true));
        _change = KeyUi.Button("RecoverySetPassword", async (_, _) => await RunAsync(ChangeAsync));
        _actions.Children.Add(_change);
        root.Children.Add(new ScrollViewer { Content = _actions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(_status);
        var close = KeyUi.Button("RecoveryReturn", (_, _) => Close()); close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right; footer.Children.Add(close);
        Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root;
        _timer.Tick += (_, _) => Update(); _timer.Start();
        Closed += async (_, _) =>
        {
            _closed = true; _timer.Stop(); _stop.Cancel(); _code.Clear(); _password.Clear(); _confirmation.Clear();
            try { await _client.CloseAsync(); } catch (Exception) { /* The dialog is already closed; never display provider details. */ }
        };
        Update();
    }
    private void Update()
    {
        if (_closed) return;
        var stage = _client.Stage;
        int seconds = Math.Max(0, (int)Math.Ceiling((_client.ResendAt - DateTimeOffset.UtcNow).TotalSeconds));
        _email.IsEnabled = stage == PasswordRecoveryStage.New;
        _send.IsEnabled = !_busy && seconds == 0 && stage is PasswordRecoveryStage.New or PasswordRecoveryStage.AwaitingCode;
        _send.Content = seconds > 0 && stage == PasswordRecoveryStage.AwaitingCode ? string.Format(Locale.T("RecoveryWait"), seconds) : Locale.T("RecoverySend");
        _code.IsEnabled = !_busy && stage == PasswordRecoveryStage.AwaitingCode;
        _verify.IsEnabled = !_busy && stage == PasswordRecoveryStage.AwaitingCode;
        _password.IsEnabled = _confirmation.IsEnabled = !_busy && stage == PasswordRecoveryStage.Verified;
        _change.IsEnabled = !_busy && stage == PasswordRecoveryStage.Verified && _client.PasswordRetryAt <= DateTimeOffset.UtcNow;
    }
    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true; _actions.IsEnabled = false; _status.Foreground = Brushes.Firebrick; _status.Text = Locale.T("Working");
        try { await work(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) _status.Text = Locale.Error(error); }
        finally { _busy = false; if (!_closed) { _actions.IsEnabled = true; Update(); } }
    }
    private async Task SendAsync()
    {
        await _client.RequestCodeAsync(_email.Text, _stop.Token);
        if (_closed) return;
        _status.Foreground = (Brush)Application.Current.Resources["Muted"];
        _status.Text = Locale.T("RecoverySent"); _code.Focus();
    }
    private async Task VerifyAsync()
    {
        string code = _code.Text.Trim(); _code.Clear();
        await _client.VerifyCodeAsync(code, _stop.Token);
        if (_closed) return;
        _status.Foreground = (Brush)Application.Current.Resources["Muted"];
        _status.Text = Locale.T("RecoveryVerified"); _password.Focus();
    }
    private async Task ChangeAsync()
    {
        string password = _password.Password, confirmation = _confirmation.Password;
        _password.Clear(); _confirmation.Clear();
        PasswordRecoveryClient.ValidatePasswords(password, confirmation);
        var status = await _client.SecondFactor.MfaStatusAsync(_stop.Token);
        if (_closed) return;
        if (status.HasVerifiedFactor && !status.IsAal2 &&
            new AccountSecurityWindow(_client.SecondFactor, requireVerification: true, allowFactorManagement: false) { Owner = this }.ShowDialog() != true)
        { _status.Text = Locale.T("RECOVERY_MFA_REQUIRED"); return; }
        var result = await _client.ChangePasswordAsync(password, confirmation, _stop.Token);
        if (_closed) return;
        PasswordChanged = result.PasswordChanged;
        _status.Foreground = result.GlobalSignOutConfirmed ? Brushes.DarkGreen : Brushes.Firebrick;
        _status.Text = Locale.T(result.GlobalSignOutConfirmed ? "RecoveryCompleted" : "RecoveryCompletedLogoutUnknown");
    }
}
