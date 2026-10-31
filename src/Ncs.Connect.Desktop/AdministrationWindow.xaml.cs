using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

public sealed record AdminCustomerRow(AdminCustomer Value)
{
    public string Email => Value.Email;
    public string Status => Locale.T("subscription." + Value.Subscription.Status);
    public string Expiry => Value.Subscription.ExpiresAt?.ToLocalTime().ToString("g") ?? "—";
}
public sealed record AdminHistoryRow(AdminHistory Value)
{
    public string Time => Value.CreatedAt.ToLocalTime().ToString("g");
    public string Action => Locale.T("admin.action." + Value.Action) +
        (Value.Days is { } days ? " · " + days.ToString(CultureInfo.CurrentCulture) + " " + Locale.T("AdminDays") : "");
    public string Details => (Value.ActorEmail ?? Locale.T("AdminServerActor")) + "\n" + Value.Note + "\n" +
        (Value.Succeeded ? Locale.T("AdminCompleted") : Locale.T(Value.Code == "IDEMPOTENCY_MISMATCH" ? "AdminChangeMismatch" : Value.Code ?? "SERVICE_UNAVAILABLE"));
}

public partial class AdministrationWindow : Window
{
    private readonly AdministrationClient _client;
    private readonly ActivationKeyClient? _keys;
    private readonly OrdersClient? _orders;
    private readonly Uri _server;
    private readonly Guid _actor;
    private readonly AdminPendingJournal _journal;
    private readonly CancellationTokenSource _stop = new();
    private readonly ObservableCollection<AdminCustomerRow> _customers = [];
    private readonly ObservableCollection<AdminHistoryRow> _history = [];
    private AdminSubscriptionChange? _pending;
    private Guid? _cursor;
    private bool _busy, _loading, _journalUnavailable, _revoked;
    private string _search = "";
    public AdministrationWindow(AdministrationClient client, Uri server, Guid actorId, ActivationKeyClient? keys = null, OrdersClient? orders = null)
    {
        _client = client; _keys = keys; _orders = orders; _server = server; _actor = actorId;
        _journal = new AdminPendingJournal(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NCS", "Connect", "admin-pending"), server, actorId, new WindowsAdminJournalProtection());
        InitializeComponent(); Title = "NCS Connect · " + Locale.T("Administration");
        Width = Math.Min(1180, SystemParameters.WorkArea.Width); Height = Math.Min(780, SystemParameters.WorkArea.Height);
        MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
        MinWidth = Math.Min(740, MaxWidth); MinHeight = Math.Min(560, MaxHeight);
        CustomerList.ItemsSource = _customers; HistoryList.ItemsSource = _history;
        EmailColumn.Header = Locale.T("Email"); StatusColumn.Header = Locale.T("SubscriptionStatus"); ExpiryColumn.Header = Locale.T("SubscriptionExpiry");
        HistoryTimeColumn.Header = Locale.T("AdminWhen"); HistoryActionColumn.Header = Locale.T("AdminAction"); HistoryNoteColumn.Header = Locale.T("AdminDetails");
        Loaded += async (_, _) => await WorkAsync(async () =>
        {
            _pending = _journal.Load();
            await LoadCustomersAsync(true);
            if (_pending is not null) await ResolvePendingAsync(false, false);
        });
        Closed += (_, _) => _stop.Cancel();
        UpdateControls();
    }
    private void UpdateControls()
    {
        bool read = !_busy && !_revoked;
        ActivationKeysButton.IsEnabled = read && _keys is not null;
        OrdersButton.IsEnabled = read && _orders is not null;
        bool edit = read && !_journalUnavailable && _pending is null && CustomerList.SelectedItem is AdminCustomerRow;
        SearchBox.IsEnabled = SearchButton.IsEnabled = CustomerList.IsEnabled = read && _pending is null;
        MoreButton.IsEnabled = read && _pending is null && _cursor is not null;
        PlanBox.IsEnabled = DaysBox.IsEnabled = ReasonBox.IsEnabled = edit;
        string? state = (CustomerList.SelectedItem as AdminCustomerRow)?.Value.Subscription.Status;
        GrantButton.IsEnabled = edit && state != "suspended";
        SuspendButton.IsEnabled = edit && (state is "active" or "expired");
        ResumeButton.IsEnabled = edit && state == "suspended";
        PendingPanel.Visibility = _pending is null ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.IsEnabled = CancelPendingButton.IsEnabled = read && !_journalUnavailable && _pending is not null;
        PendingLabel.Text = _pending is null ? "" : Locale.T("AdminCustomerId") + ": " + _pending.CustomerId.ToString("D") +
            "\n" + Locale.T("AdminRequestId") + ": " + _pending.ClientRequestId.ToString("D");
    }
    private async Task WorkAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true; StatusText.Text = Locale.T("Working"); UpdateControls();
        try
        {
            await action();
            if (StatusText.Text == Locale.T("Working")) StatusText.Text = Locale.T("Ready");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (e is ConnectException { Code: "ADMIN_REQUIRED" })
            { _revoked = true; _customers.Clear(); _history.Clear(); CustomerTitle.Text = Locale.T("AdminChooseCustomer"); CustomerSummary.Text = ""; }
            if (e is ConnectException { Code: "ADMIN_JOURNAL_UNAVAILABLE" }) _journalUnavailable = true;
            if (_pending is null && !_journalUnavailable)
            {
                try { _pending = _journal.Load(); }
                catch (Exception) { _journalUnavailable = true; }
            }
            StatusText.Text = e is ConnectException { Code: "IDEMPOTENCY_MISMATCH" } ? Locale.T("AdminChangeMismatch") : Locale.Error(e);
        }
        finally { _busy = false; UpdateControls(); }
    }
    private async Task LoadCustomersAsync(bool reset)
    {
        Guid? selected = _pending?.CustomerId ?? (CustomerList.SelectedItem as AdminCustomerRow)?.Value.Id;
        if (reset) _search = SearchBox.Text.Trim();
        var page = await _client.CustomersAsync(_search, reset ? null : _cursor, _stop.Token);
        _loading = true;
        try
        {
            if (reset) _customers.Clear();
            foreach (var item in page.Items) if (!_customers.Any(x => x.Value.Id == item.Id)) _customers.Add(new(item));
            _cursor = page.NextCursor;
            if (_pending is not null && !_customers.Any(x => x.Value.Id == _pending.CustomerId))
                _customers.Insert(0, new(await _client.CustomerAsync(_pending.CustomerId, _stop.Token)));
            CustomerList.SelectedItem = _customers.FirstOrDefault(x => x.Value.Id == selected) ?? _customers.FirstOrDefault();
        }
        finally { _loading = false; }
        ShowSelected(); await LoadHistoryAsync();
    }
    private void ShowSelected()
    {
        _history.Clear();
        if (CustomerList.SelectedItem is not AdminCustomerRow row)
        { CustomerTitle.Text = Locale.T("AdminChooseCustomer"); CustomerSummary.Text = ""; return; }
        CustomerTitle.Text = row.Email;
        CustomerSummary.Text = Locale.T("AdminCustomerId") + ": " + row.Value.Id.ToString("D") + "\n" +
            row.Status + " · " + (row.Value.Subscription.PlanCode ?? "—") + "\n" + Locale.T("SubscriptionExpiry") + ": " + row.Expiry;
        PlanBox.Text = row.Value.Subscription.PlanCode ?? "development"; ReasonBox.Clear();
        if (_pending is { } p && p.CustomerId == row.Value.Id)
        { PlanBox.Text = p.PlanCode ?? PlanBox.Text; DaysBox.Text = p.Days?.ToString(CultureInfo.InvariantCulture) ?? "30"; ReasonBox.Text = p.Note; }
    }
    private async Task LoadHistoryAsync()
    {
        if (CustomerList.SelectedItem is not AdminCustomerRow row) return;
        var history = await _client.HistoryAsync(row.Value.Id, _stop.Token);
        if ((CustomerList.SelectedItem as AdminCustomerRow)?.Value.Id != row.Value.Id) return;
        _history.Clear(); foreach (var item in history) _history.Add(new(item));
    }
    private async Task RefreshCustomerAsync(Guid id)
    {
        var value = await _client.CustomerAsync(id, _stop.Token);
        _loading = true;
        try
        {
            var old = _customers.FirstOrDefault(x => x.Value.Id == id);
            var row = new AdminCustomerRow(value);
            if (old is null) _customers.Insert(0, row); else _customers[_customers.IndexOf(old)] = row;
            CustomerList.SelectedItem = row;
        }
        finally { _loading = false; }
        ShowSelected(); await LoadHistoryAsync();
    }
    private async Task ResolvePendingAsync(bool send, bool cancel)
    {
        if (_pending is not { } pending) return;
        var lookup = await _client.ChangeStatusAsync(pending.ClientRequestId, _stop.Token);
        AdminChangeResult? result = null;
        if (lookup.Found)
        {
            if (lookup.CustomerId != pending.CustomerId) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            result = lookup.Result;
        }
        else if (send || cancel) result = await _client.ChangeAsync(pending, cancel, _stop.Token);
        if (result is null) { StatusText.Text = Locale.T("AdminPendingHelp"); return; }
        _journal.Clear(pending.ClientRequestId); _pending = null;
        await RefreshCustomerAsync(pending.CustomerId);
        StatusText.Text = result.Succeeded ? Locale.T(result.Applied ? "AdminSaved" : "AdminAlreadyHandled") :
            Locale.T(result.Code == "IDEMPOTENCY_MISMATCH" ? "AdminChangeMismatch" : result.Code ?? "SERVICE_UNAVAILABLE");
    }
    private async Task StartChangeAsync(string kind, bool? suspended)
    {
        await WorkAsync(async () =>
        {
            if (_pending is not null || _journalUnavailable) throw new ConnectException("ADMIN_CHANGE_PENDING");
            if (CustomerList.SelectedItem is not AdminCustomerRow row) throw new ConnectException("CUSTOMER_INPUT_INVALID");
            int? days = null; string? plan = null;
            if (kind == "grant")
            {
                if (!int.TryParse(DaysBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count))
                    throw new ConnectException("CUSTOMER_INPUT_INVALID");
                days = count; plan = PlanBox.Text.Trim();
            }
            var change = new AdminSubscriptionChange(row.Value.Id, Guid.NewGuid(), kind, days, plan, suspended, ReasonBox.Text.Trim());
            AdminInput.Validate(change);
            _journal.Save(change); _pending = change; UpdateControls();
            await ResolvePendingAsync(true, false);
        });
    }
    private async void SearchClicked(object sender, RoutedEventArgs e) => await WorkAsync(() => LoadCustomersAsync(true));
    private async void SearchKeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter && SearchButton.IsEnabled) { e.Handled = true; await WorkAsync(() => LoadCustomersAsync(true)); } }
    private async void MoreClicked(object sender, RoutedEventArgs e) => await WorkAsync(() => LoadCustomersAsync(false));
    private async void CustomerChanged(object sender, SelectionChangedEventArgs e)
    { if (!_loading && !_busy) await WorkAsync(async () => { ShowSelected(); await LoadHistoryAsync(); }); }
    private async void GrantClicked(object sender, RoutedEventArgs e) => await StartChangeAsync("grant", null);
    private async void SuspendClicked(object sender, RoutedEventArgs e) => await StartChangeAsync("set_suspended", true);
    private async void ResumeClicked(object sender, RoutedEventArgs e) => await StartChangeAsync("set_suspended", false);
    private async void RetryClicked(object sender, RoutedEventArgs e) => await WorkAsync(() => ResolvePendingAsync(true, false));
    private async void CancelPendingClicked(object sender, RoutedEventArgs e) => await WorkAsync(() => ResolvePendingAsync(false, true));
    private void ActivationKeysClicked(object sender, RoutedEventArgs e)
    {
        if (_keys is null || _revoked || _busy) return;
        var row = CustomerList.SelectedItem as AdminCustomerRow;
        new ActivationKeysWindow(_keys, _server, _actor, row?.Value.Id, row?.Email) { Owner = this }.ShowDialog();
    }
    private async void OrdersClicked(object sender, RoutedEventArgs e)
    {
        if (_orders is null || _revoked || _busy) return;
        var row = CustomerList.SelectedItem as AdminCustomerRow;
        new OrdersWindow(_orders, _server, _actor, true, row?.Value.Id, row?.Email) { Owner = this }.ShowDialog();
        await WorkAsync(() => LoadCustomersAsync(true));
    }

}
