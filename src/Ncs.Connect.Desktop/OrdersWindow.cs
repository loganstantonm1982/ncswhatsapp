using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

public sealed record OrderRow(OrderView Value)
{
    public string Number => Value.OrderNumber;
    public string Customer => Value.CustomerEmail;
    public string Amount => OrderMoney.Format(Value.AmountMinor, Value.Currency);
    public string Status => Locale.T("order." + Value.Status) + (Value.IsTest ? " · TEST" : "");
    public string Activation => Locale.T(Value.FulfilledAt is not null ? "OrdersGranted" : Value.Status == "paid" ? "OrdersWaiting" : "OrdersNotGranted");
}
public sealed record OrderHistoryRow(OrderHistory Value)
{
    public string Time => Value.CreatedAt.ToLocalTime().ToString("g");
    public string Details => Time + " · " + Locale.T("order.action." + Value.Kind) + " · " + Value.ActorEmail + "\n" + Value.Note + "\n" +
        Locale.T(Value.Succeeded ? Value.Applied ? "OrdersApplied" : "OrdersResolved" : Value.Code ?? "SERVICE_UNAVAILABLE");
}

public sealed class OrdersWindow : Window
{
    private readonly OrdersClient _client;
    private readonly bool _admin;
    private readonly Guid? _customer;
    private readonly KeyOperationJournal<OrderCommand>? _journal;
    private readonly CancellationTokenSource _stop = new();
    private readonly ObservableCollection<OrderRow> _rows = [];
    private readonly ObservableCollection<OrderHistoryRow> _history = [];
    private readonly DataGrid _list = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowBackground = Brushes.White, AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(242, 247, 245)) };
    private readonly TextBox _details = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _createFields = new(), _paymentFields = new(), _pendingPanel = new();
    private readonly TextBox _plan = new() { Text = "development", MaxLength = 40 }, _days = new() { Text = "30", MaxLength = 4 }, _quote = new() { MaxLength = 40 };
    private readonly ComboBox _currency = new() { ItemsSource = OrderMoney.Currencies, SelectedItem = "USD" };
    private readonly CheckBox _test = new() { IsChecked = true }, _verified = new();
    private readonly TextBox _quoteNote = new() { MaxLength = 500, Height = 65, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _received = new() { MaxLength = 40 }, _source = new() { MaxLength = 80 }, _reference = new() { MaxLength = 120 };
    private readonly ComboBox _paidCurrency = new() { ItemsSource = OrderMoney.Currencies };
    private readonly TextBox _actionNote = new() { MaxLength = 500, Height = 65, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _pendingText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _refresh, _more, _create, _confirm, _cancelOrder, _fulfill, _retry, _cancelPending;
    private readonly TabControl _tabs = new();
    private OrderCommand? _pending;
    private OrderView? _selected;
    private Guid? _cursor;
    private bool _busy, _broken, _revoked, _loading;

    public OrdersWindow(OrdersClient client, Uri server, Guid actor, bool admin, Guid? customer = null, string? customerEmail = null)
    {
        _client = client; _admin = admin; _customer = customer;
        if (admin) _journal = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NCS", "Connect", "order-pending"),
            server, actor, "billing-command", new WindowsAdminJournalProtection(), c => c.ClientRequestId, OrderInput.Validate, "ORDER_LOCAL_SAVE_FAILED", "ORDER_PENDING");
        Title = "NCS Connect · " + Locale.T(admin ? "OrdersAdmin" : "OrdersMine"); KeyUi.Size(this, 1140, 790);
        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel(); header.Children.Add(new TextBlock { Text = Locale.T(admin ? "OrdersAdmin" : "OrdersMine"), FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(KeyUi.Text(admin ? "OrdersAdminHelp" : "OrdersCustomerHelp", true)); layout.Children.Add(header);
        var manage = new Grid { Margin = new Thickness(10) };
        manage.ColumnDefinitions.Add(new() { Width = new GridLength(1.15, GridUnitType.Star), MinWidth = 210 }); manage.ColumnDefinitions.Add(new() { Width = new GridLength(8) }); manage.ColumnDefinitions.Add(new() { Width = new GridLength(1.45, GridUnitType.Star), MinWidth = 260 });
        var left = new Grid(); left.RowDefinitions.Add(new() { Height = GridLength.Auto }); left.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var readButtons = new WrapPanel(); _refresh = KeyUi.Button("Refresh", async (_, _) => await WorkAsync(() => LoadAsync(true)));
        _more = KeyUi.Button("More", async (_, _) => await WorkAsync(() => LoadAsync(false))); readButtons.Children.Add(_refresh); readButtons.Children.Add(_more); left.Children.Add(readButtons);
        foreach (var (label, prop, width) in new[] { ("OrdersNumber", "Number", 1.5), ("OrdersAmount", "Amount", 1d), ("SubscriptionStatus", "Status", 1d), ("OrdersActivation", "Activation", 1d) })
        {
            var style = new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap)); style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(4, 5, 4, 5)));
            _list.Columns.Add(new DataGridTextColumn { Header = new TextBlock { Text = Locale.T(label), TextWrapping = TextWrapping.Wrap }, Binding = new Binding(prop) { Mode = BindingMode.OneWay }, Width = new DataGridLength(width, DataGridLengthUnitType.Star), ElementStyle = style });
        }
        _list.ItemsSource = _rows; _list.SelectionChanged += async (_, _) => { if (!_loading && !_busy) await WorkAsync(LoadSelectedAsync); };
        Grid.SetRow(_list, 1); left.Children.Add(_list); manage.Children.Add(left);
        var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Color.FromRgb(197, 213, 209)) }; Grid.SetColumn(splitter, 1); manage.Children.Add(splitter);
        var right = new StackPanel { Margin = new Thickness(8, 0, 0, 0) }; right.Children.Add(_details);
        var copy = KeyUi.Button("OrdersCopyNumber", (_, _) => { if (_selected is null) return; try { Clipboard.SetText(_selected.OrderNumber); _status.Text = Locale.T("OrdersCopied"); } catch (Exception) { _status.Text = Locale.T("KeysCopyFailed"); } }); right.Children.Add(copy);
        KeyUi.Field(_paymentFields, "OrdersAmountReceived", _received); KeyUi.Field(_paymentFields, "OrdersCurrency", _paidCurrency);
        KeyUi.Field(_paymentFields, "OrdersPaymentSource", _source); KeyUi.Field(_paymentFields, "OrdersPaymentReference", _reference);
        KeyUi.Field(_paymentFields, "OrdersInternalNote", _actionNote);
        _verified.Content = new TextBlock { Text = Locale.T("OrdersVerifyFunds"), TextWrapping = TextWrapping.Wrap };
        _verified.Checked += (_, _) => Controls(); _verified.Unchecked += (_, _) => Controls(); _paymentFields.Children.Add(_verified);
        var actionButtons = new WrapPanel();
        _confirm = KeyUi.Button("OrdersConfirmPayment", async (_, _) => await StartAsync("confirm_payment"));
        _cancelOrder = KeyUi.Button("OrdersCancelOrder", async (_, _) => await StartAsync("cancel"));
        _fulfill = KeyUi.Button("OrdersFulfill", async (_, _) => await StartAsync("fulfill"));
        actionButtons.Children.Add(_confirm); actionButtons.Children.Add(_cancelOrder); actionButtons.Children.Add(_fulfill); _paymentFields.Children.Add(actionButtons);
        _paymentFields.Visibility = admin ? Visibility.Visible : Visibility.Collapsed; right.Children.Add(_paymentFields);
        var historyList = new ListBox { ItemsSource = _history, Height = 180, DisplayMemberPath = "Details", HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
        var historyStyle = new Style(typeof(ListBoxItem)); historyStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch)); historyList.ItemContainerStyle = historyStyle;
        var historyTemplate = new DataTemplate(); var visual = new FrameworkElementFactory(typeof(TextBlock)); visual.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        visual.SetBinding(TextBlock.TextProperty, new Binding("Details") { Mode = BindingMode.OneWay }); historyTemplate.VisualTree = visual; historyList.ClearValue(ItemsControl.DisplayMemberPathProperty); historyList.ItemTemplate = historyTemplate;
        if (admin) { right.Children.Add(KeyUi.Text("AdminHistory")); right.Children.Add(historyList); }
        var rightScroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetColumn(rightScroll, 2); manage.Children.Add(rightScroll);
        _tabs.Items.Add(new TabItem { Header = Locale.T("OrdersList"), Content = manage });
        var createPanel = new StackPanel { Margin = new Thickness(16), MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Left };
        createPanel.Children.Add(new TextBlock { Text = customerEmail ?? Locale.T("OrdersChooseCustomer"), TextWrapping = TextWrapping.Wrap, FontSize = 18, FontWeight = FontWeights.SemiBold });
        KeyUi.Field(_createFields, "SubscriptionPlan", _plan); KeyUi.Field(_createFields, "AdminDays", _days); KeyUi.Field(_createFields, "OrdersCurrency", _currency); KeyUi.Field(_createFields, "OrdersQuoteAmount", _quote);
        _test.Content = new TextBlock { Text = Locale.T("OrdersIsTest"), TextWrapping = TextWrapping.Wrap }; _createFields.Children.Add(_test);
        KeyUi.Field(_createFields, "OrdersQuoteNote", _quoteNote); createPanel.Children.Add(_createFields);
        _create = KeyUi.Button("OrdersCreate", async (_, _) => await CreateAsync()); createPanel.Children.Add(_create);
        if (admin) _tabs.Items.Add(new TabItem { Header = Locale.T("OrdersCreateTab"), Content = new ScrollViewer { Content = createPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } });
        Grid.SetRow(_tabs, 1); layout.Children.Add(_tabs);
        _pendingPanel.Background = new SolidColorBrush(Color.FromRgb(255, 244, 214)); _pendingPanel.Margin = new Thickness(0, 10, 0, 0);
        _pendingPanel.Children.Add(KeyUi.Text("OrdersPendingHelp")); _pendingPanel.Children.Add(_pendingText);
        var pendingButtons = new WrapPanel(); _retry = KeyUi.Button("Retry", async (_, _) => await WorkAsync(() => ResolveAsync(true, false)));
        _cancelPending = KeyUi.Button("OrdersCancelPending", async (_, _) => await WorkAsync(() => ResolveAsync(false, true))); pendingButtons.Children.Add(_retry); pendingButtons.Children.Add(_cancelPending); _pendingPanel.Children.Add(pendingButtons);
        var pendingScroll = new ScrollViewer { Content = _pendingPanel, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(pendingScroll, 2); layout.Children.Add(pendingScroll); Grid.SetRow(_status, 3); layout.Children.Add(_status); Content = layout;
        Loaded += async (_, _) => await WorkAsync(async () => { _pending = _journal?.Load(); if (_pending is not null) await ResolveAsync(false, false); await LoadAsync(true); });
        Closed += (_, _) => _stop.Cancel(); Controls();
    }
    private void Controls()
    {
        bool read = !_busy && !_revoked, edit = read && _admin && !_broken && _pending is null;
        _refresh.IsEnabled = read; _more.IsEnabled = read && _cursor is not null; _list.IsEnabled = read && _pending is null;
        _createFields.IsEnabled = _create.IsEnabled = edit && _customer is not null;
        _paymentFields.IsEnabled = edit && _selected is not null;
        _confirm.IsEnabled = edit && _selected?.Status == "pending" && _verified.IsChecked == true;
        _cancelOrder.IsEnabled = edit && _selected?.Status == "pending";
        _fulfill.IsEnabled = edit && _selected is { Status: "paid", FulfilledAt: null };
        _pendingPanel.Visibility = _pending is null ? Visibility.Collapsed : Visibility.Visible;
        _retry.IsEnabled = _cancelPending.IsEnabled = read && !_broken && _pending is not null;
        _pendingText.Text = _pending is null ? "" : Locale.T("order.action." + _pending.Kind) + " · " + _pending.OrderId.ToString("D") + "\n" + _pending.Note;
    }
    private async Task WorkAsync(Func<Task> work)
    {
        if (_busy) return; _busy = true; _status.Text = Locale.T("Working"); Controls();
        try { await work(); if (_status.Text == Locale.T("Working")) _status.Text = Locale.T("Ready"); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (e is ConnectException { Code: "ORDER_LOCAL_SAVE_FAILED" }) _broken = true;
            if (e is ConnectException { Code: "ADMIN_REQUIRED" }) { _revoked = true; _rows.Clear(); _history.Clear(); _details.Clear(); _selected = null; }
            if (_pending is null && !_broken && _journal is not null) { try { _pending = _journal.Load(); } catch (Exception) { _broken = true; } }
            _status.Text = Locale.T(e is ConnectException { Code: "IDEMPOTENCY_MISMATCH" } ? "OrdersMismatch" : e is ConnectException c ? c.Code : "SERVICE_UNAVAILABLE");
        }
        finally { _busy = false; Controls(); }
    }
    private async Task LoadAsync(bool reset, Guid? desired = null)
    {
        Guid? selected = desired ?? _pending?.OrderId ?? _selected?.Id;
        var page = _admin ? await _client.AdminOrdersAsync(_customer, reset ? null : _cursor, _stop.Token) : await _client.MyOrdersAsync(reset ? null : _cursor, _stop.Token);
        _loading = true;
        try
        {
            if (reset) _rows.Clear(); foreach (var item in page.Items) if (!_rows.Any(x => x.Value.Id == item.Id)) _rows.Add(new(item)); _cursor = page.NextCursor;
            if (desired is not null && !_rows.Any(x => x.Value.Id == desired)) _rows.Insert(0, new(await _client.GetAsync(desired.Value, _admin, _stop.Token)));
            _list.SelectedItem = _rows.FirstOrDefault(x => x.Value.Id == selected) ?? _rows.FirstOrDefault();
        }
        finally { _loading = false; }
        await LoadSelectedAsync();
    }
    private async Task LoadSelectedAsync()
    {
        _history.Clear();
        if (_list.SelectedItem is not OrderRow row) { _selected = null; _details.Text = Locale.T("OrdersChooseOrder"); return; }
        _selected = await _client.GetAsync(row.Value.Id, _admin, _stop.Token); var o = _selected;
        string activation = Locale.T(o.FulfilledAt is not null ? "OrdersGranted" : o.Status == "paid" ? "OrdersWaiting" : "OrdersNotGranted");
        _details.Text = o.OrderNumber + "\n" + o.CustomerEmail + "\n" + (o.IsTest ? Locale.T("OrdersTestLabel") + "\n" : "") +
            Locale.T("SubscriptionStatus") + ": " + Locale.T("order." + o.Status) + "\n" + OrderMoney.Format(o.AmountMinor, o.Currency) + " · " + o.PlanCode + " · " + o.Days + " " + Locale.T("AdminDays") +
            "\n" + Locale.T("OrdersCreatedAt") + ": " + o.CreatedAt.ToLocalTime().ToString("g") +
            (o.PaidAt is null ? "" : "\n" + Locale.T("OrdersPaidAt") + ": " + o.PaidAt.Value.ToLocalTime().ToString("g")) +
            "\n" + Locale.T("OrdersActivation") + ": " + activation + (o.FulfillmentCode is null ? "" : "\n" + Locale.T(o.FulfillmentCode == "SUBSCRIPTION_SUSPENDED" ? "SUBSCRIPTION_SUSPENDED" : "OrdersActivationBlocked")) +
            "\n" + o.Note + (_admin && o.PaymentSource is not null ? "\n" + o.PaymentSource + " · " + o.PaymentReference + "\n" + o.PaymentNote + "\n" + Locale.T("OrdersRecordedBy") + ": " + o.PaidByEmail : "") +
            (_admin && o.CancelNote is not null ? "\n" + Locale.T("order.cancelled") + ": " + o.CancelledByEmail + " · " + o.CancelNote : "");
        _received.Text = OrderMoney.Amount(o.AmountMinor, o.Currency); _paidCurrency.SelectedItem = o.Currency;
        _source.Text = o.IsTest ? "TEST_LEDGER" : ""; _reference.Clear(); _actionNote.Clear(); _verified.IsChecked = false;
        if (_admin) foreach (var item in await _client.HistoryAsync(o.Id, _stop.Token)) _history.Add(new(item));
    }
    private async Task CreateAsync() => await WorkAsync(async () =>
    {
        if (_customer is null || !int.TryParse(_days.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days) || _currency.SelectedItem is not string currency) throw new ConnectException("ORDER_INPUT_INVALID");
        var command = new OrderCommand(Guid.NewGuid(), Guid.NewGuid(), "create", _customer, days, _plan.Text.Trim(), OrderMoney.Parse(_quote.Text, currency), currency, _quoteNote.Text.Trim(), null, null, _test.IsChecked == true);
        await SaveAndSendAsync(command); _tabs.SelectedIndex = 0;
    });
    private async Task StartAsync(string kind) => await WorkAsync(async () =>
    {
        if (_selected is not { } order) throw new ConnectException("ORDER_INPUT_INVALID");
        long? amount = null; string? currency = null, source = null, reference = null;
        if (kind == "confirm_payment")
        {
            if (_verified.IsChecked != true || _paidCurrency.SelectedItem is not string selected) throw new ConnectException("ORDER_INPUT_INVALID");
            currency = selected; amount = OrderMoney.Parse(_received.Text, currency); source = OrderInput.Source(_source.Text); reference = OrderInput.Reference(_reference.Text);
        }
        await SaveAndSendAsync(new(Guid.NewGuid(), order.Id, kind, null, null, null, amount, currency, _actionNote.Text.Trim(), source, reference, null));
    });
    private async Task SaveAndSendAsync(OrderCommand command)
    {
        if (_journal is null || _pending is not null) throw new ConnectException("ORDER_PENDING");
        OrderInput.Validate(command); _journal.Save(command); _pending = command; Controls(); await ResolveAsync(true, false);
    }
    private async Task ResolveAsync(bool send, bool cancel)
    {
        if (_pending is not { } command || _journal is null) return;
        var lookup = await _client.StatusAsync(command.ClientRequestId, _stop.Token);
        var result = lookup.Found ? lookup.Result : send || cancel ? await _client.CommandAsync(command, cancel, _stop.Token) : null;
        if (result is null) { _status.Text = Locale.T("OrdersPendingHelp"); return; }
        if (result.Order is { } value) OrderInput.Match(command, value);
        _journal.Clear(command.ClientRequestId); _pending = null;
        await LoadAsync(true, result.Order?.Id);
        _status.Text = result.Succeeded ? Locale.T("OrdersResolved") : Locale.T(result.Code ?? "SERVICE_UNAVAILABLE");
    }
}
