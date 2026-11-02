using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

public sealed class RegistrationWindow : Window
{
    private readonly RegistrationClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly StackPanel _actions = new();
    private readonly TextBox _email = new(), _code = new() { MaxLength = 10 };
    private readonly PasswordBox _password = new(), _confirmation = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button _create, _verify, _resend;
    private bool _busy, _closed;
    public string Email => _email.Text.Trim();
    public bool EmailVerified { get; private set; }

    public RegistrationWindow(RegistrationClient client, string email)
    {
        _client = client; _email.Text = email;
        Title = Locale.T("CreateAccount"); KeyUi.Size(this, 660, 760);
        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _actions.Children.Add(KeyUi.Text("RegistrationHelp", true));
        KeyUi.Field(_actions, "Email", _email);
        KeyUi.Field(_actions, "Password", _password);
        KeyUi.Field(_actions, "RegistrationConfirmPassword", _confirmation);
        _actions.Children.Add(KeyUi.Text("RegistrationPasswordHelp", true));
        _create = KeyUi.Button("RegistrationCreate", async (_, _) => await RunAsync(CreateAsync));
        _actions.Children.Add(_create);
        KeyUi.Field(_actions, "RegistrationCode", _code);
        _verify = KeyUi.Button("RegistrationVerify", async (_, _) => await RunAsync(VerifyAsync));
        _actions.Children.Add(_verify);
        _resend = KeyUi.Button("RegistrationResend", async (_, _) => await RunAsync(ResendAsync));
        _actions.Children.Add(_resend);
        root.Children.Add(new ScrollViewer { Content = _actions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(_status);
        var close = KeyUi.Button("RecoveryReturn", (_, _) => Close());
        close.IsCancel = true; close.HorizontalAlignment = HorizontalAlignment.Right; footer.Children.Add(close);
        Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root;
        _timer.Tick += (_, _) => Update(); _timer.Start();
        Closed += (_, _) =>
        {
            _closed = true; _timer.Stop(); _stop.Cancel(); _client.Dispose();
            _password.Clear(); _confirmation.Clear(); _code.Clear();
        };
        Update();
    }
    private void Update()
    {
        if (_closed) return;
        var stage = _client.Stage;
        double seconds = Math.Max(0, Math.Ceiling((_client.ResendAt - DateTimeOffset.UtcNow).TotalSeconds));
        _email.IsEnabled = _password.IsEnabled = _confirmation.IsEnabled = !_busy && stage == RegistrationStage.New;
        _create.IsEnabled = !_busy && seconds == 0 && stage == RegistrationStage.New;
        _create.Content = seconds > 0 && stage == RegistrationStage.New ? string.Format(Locale.T("RegistrationWait"), seconds.ToString("0")) : Locale.T("RegistrationCreate");
        _code.IsEnabled = !_busy && stage == RegistrationStage.AwaitingCode;
        _verify.IsEnabled = _code.IsEnabled && _client.VerifyAt <= DateTimeOffset.UtcNow;
        _resend.IsEnabled = !_busy && seconds == 0 && stage == RegistrationStage.AwaitingCode;
        _resend.Content = seconds > 0 ? string.Format(Locale.T("RegistrationWait"), seconds.ToString("0")) : Locale.T("RegistrationResend");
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
    private async Task CreateAsync()
    {
        string password = _password.Password, confirmation = _confirmation.Password;
        _password.Clear(); _confirmation.Clear();
        await _client.CreateAsync(_email.Text, password, confirmation, _stop.Token);
        if (_closed) return;
        _status.Foreground = (Brush)Application.Current.Resources["Muted"];
        _status.Text = Locale.T("RegistrationSent"); _code.Focus();
    }
    private async Task ResendAsync()
    {
        await _client.ResendAsync(_stop.Token);
        if (_closed) return;
        _status.Foreground = (Brush)Application.Current.Resources["Muted"];
        _status.Text = Locale.T("RegistrationSent"); _code.Focus();
    }
    private async Task VerifyAsync()
    {
        string code = _code.Text.Trim(); _code.Clear();
        var result = await _client.VerifyAsync(code, _stop.Token);
        if (_closed) return;
        EmailVerified = result.EmailVerified;
        _status.Foreground = result.LocalSignOutConfirmed ? Brushes.DarkGreen : Brushes.Firebrick;
        _status.Text = Locale.T(result.LocalSignOutConfirmed ? "RegistrationVerified" : "RegistrationVerifiedLogoutUnknown");
    }
}
