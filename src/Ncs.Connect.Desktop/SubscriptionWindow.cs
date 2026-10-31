using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

/// <summary>Server-derived entitlements and optional prepaid-key activation.</summary>
public sealed class SubscriptionWindow : Window
{
    private readonly SubscriptionClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _plan = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _expiry = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _serverTime = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _permissions = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
    private readonly Button _refresh = new();

    public SubscriptionWindow(SubscriptionClient client, ActivationKeyClient? keys = null, Uri? server = null, Guid? owner = null, OrdersClient? orders = null)
    {
        _client = client;
        Title = Locale.T("Subscription");
        Width = Math.Min(580, SystemParameters.WorkArea.Width);
        Height = Math.Min(470, SystemParameters.WorkArea.Height);
        MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new Grid { Margin = new Thickness(22) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = Locale.T("Subscription"), FontSize = 24, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        AddField(body, "SubscriptionStatus", _status);
        AddField(body, "SubscriptionPlan", _plan);
        AddField(body, "SubscriptionExpiry", _expiry);
        AddField(body, "SubscriptionServerTime", _serverTime);
        _permissions.Margin = new Thickness(0, 8, 0, 14); body.Children.Add(_permissions);
        body.Children.Add(new TextBlock { Text = Locale.T("SubscriptionHelp"), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["Muted"], Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(_error);
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _refresh.Content = Locale.T("Refresh"); _refresh.Click += async (_, _) => await RefreshAsync();
        var close = new Button { Content = Locale.T("Close"), IsCancel = true };
        close.Click += (_, _) => Close();
        if (keys is not null && server is not null && owner is { } user)
        {
            var activate = new Button { Content = Locale.T("KeysActivate") };
            activate.Click += async (_, _) => { new RedeemActivationKeyWindow(keys, server, user) { Owner = this }.ShowDialog(); await RefreshAsync(); };
            buttons.Children.Add(activate);
        }
        if (orders is not null && server is not null && owner is { } customer)
        {
            var orderButton = new Button { Content = Locale.T("OrdersMine") };
            orderButton.Click += async (_, _) => { new OrdersWindow(orders, server, customer, false) { Owner = this }.ShowDialog(); await RefreshAsync(); };
            buttons.Children.Add(orderButton);
        }
        buttons.Children.Add(_refresh); buttons.Children.Add(close);
        Grid.SetRow(buttons, 1); layout.Children.Add(buttons); Content = layout;
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _stop.Cancel();
    }

    private static void AddField(Panel parent, string label, TextBlock value)
    {
        parent.Children.Add(new TextBlock { Text = Locale.T(label), FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2) });
        parent.Children.Add(value);
    }

    private async Task RefreshAsync()
    {
        _refresh.IsEnabled = false; _error.Text = Locale.T("Working");
        try
        {
            var s = await _client.GetAsync(_stop.Token);
            _status.Text = Locale.T("subscription." + s.Status);
            _plan.Text = string.IsNullOrWhiteSpace(s.PlanCode) ? "—" : s.PlanCode;
            _expiry.Text = s.ExpiresAt?.ToLocalTime().ToString("g") ?? "—";
            _serverTime.Text = s.ServerTime.ToLocalTime().ToString("g");
            _permissions.Text = Locale.T(s.CanSend && s.CanConnect ? "SubscriptionAllowed" : "SubscriptionReadOnly");
            _error.Text = "";
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e) { _error.Text = Locale.Error(e); }
        finally { _refresh.IsEnabled = true; }
    }
}
