using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;

internal static class KeyUi
{
    internal static TextBlock Text(string key, bool muted = false) => new()
    {
        Text = Locale.T(key), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 7),
        Foreground = muted ? (Brush)Application.Current.Resources["Muted"] : Brushes.Black
    };
    internal static void Field(Panel parent, string label, UIElement value)
    { parent.Children.Add(Text(label)); parent.Children.Add(value); }
    internal static Button Button(string key, RoutedEventHandler handler)
    { var b = new Button { Content = Locale.T(key) }; b.Click += handler; return b; }
    internal static string JournalDirectory => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NCS", "Connect", "key-operations");
    internal static void Size(Window window, double width, double height)
    {
        window.Width = Math.Min(width, SystemParameters.WorkArea.Width); window.Height = Math.Min(height, SystemParameters.WorkArea.Height);
        window.MaxWidth = SystemParameters.WorkArea.Width; window.MaxHeight = SystemParameters.WorkArea.Height;
        window.MinWidth = Math.Min(640, window.MaxWidth); window.MinHeight = Math.Min(500, window.MaxHeight);
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }
}

public sealed record ActivationKeyRow(ActivationKeyView Value)
{
    public string Suffix => "…" + Value.Suffix;
    public string Plan => Value.PlanCode;
    public int Days => Value.Days;
    public string Status => Locale.T("key.status." + Value.Status);
    public string Customer => Value.RestrictedEmail ?? Locale.T("KeysAnyCustomer");
    public string ClaimExpiry => Value.ClaimExpiresAt.ToLocalTime().ToString("g");
}

public sealed class ActivationKeysWindow : Window
{
    private readonly ActivationKeyClient _client;
    private readonly KeyOperationJournal<IssueActivationKey> _journal;
    private readonly Guid? _customer;
    private readonly string? _customerEmail;
    private readonly CancellationTokenSource _stop = new();
    private readonly TextBox _plan = new() { Text = "development", MaxLength = 40 };
    private readonly TextBox _days = new() { Text = "30", MaxLength = 4 };
    private readonly TextBox _claimDays = new() { Text = "30", MaxLength = 4 };
    private readonly TextBox _reason = new() { MaxLength = 500, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 65, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly CheckBox _bound = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel _fields = new();
    private readonly TextBox _code = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, FontSize = 14, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _saved = new() { Margin = new Thickness(0, 9, 0, 9) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _selected = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox _revokeReason = new() { MaxLength = 500, TextWrapping = TextWrapping.Wrap, Height = 55, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ObservableCollection<ActivationKeyRow> _rows = [];
    private readonly DataGrid _list = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, RowBackground = Brushes.White, AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(242, 247, 245)), GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly Button _create, _retry, _copy, _next, _refresh, _more, _revoke;
    private IssueActivationKey? _draft;
    private Guid? _cursor;
    private bool _busy, _confirmed, _broken, _denied;

    public ActivationKeysWindow(ActivationKeyClient client, Uri server, Guid actor, Guid? selectedCustomer, string? selectedEmail)
    {
        _client = client; _customer = selectedCustomer; _customerEmail = selectedEmail;
        _journal = new(KeyUi.JournalDirectory, server, actor, "key-issue", new WindowsAdminJournalProtection(), x => x.Id, ActivationKeyCode.Validate);
        Title = "NCS Connect · " + Locale.T("ActivationKeys"); KeyUi.Size(this, 1080, 760);
        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(new TextBlock { Text = Locale.T("ActivationKeys"), FontSize = 25, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var tabs = new TabControl(); Grid.SetRow(tabs, 1); layout.Children.Add(tabs);
        var issue = new Grid { Margin = new Thickness(12) };
        issue.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); issue.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Margin = new Thickness(0, 0, 18, 0) }; left.Children.Add(KeyUi.Text("KeysIssueHelp", true));
        KeyUi.Field(_fields, "SubscriptionPlan", _plan); KeyUi.Field(_fields, "KeysSubscriptionDays", _days); KeyUi.Field(_fields, "KeysClaimDays", _claimDays);
        _bound.Content = Locale.T("KeysRestrictCustomer") + "\n" + (selectedEmail ?? Locale.T("KeysAnyCustomer"));
        _bound.IsChecked = selectedCustomer is not null; _bound.IsEnabled = selectedCustomer is not null; _fields.Children.Add(_bound);
        KeyUi.Field(_fields, "AdminReason", _reason); left.Children.Add(_fields);
        var issueButtons = new WrapPanel(); _create = KeyUi.Button("KeysCreate", async (_, _) => await CreateAsync());
        _retry = KeyUi.Button("Retry", async (_, _) => await WorkAsync(async () => { await ResolveIssueAsync(true); await LoadListAsync(true); }));
        issueButtons.Children.Add(_create); issueButtons.Children.Add(_retry); left.Children.Add(issueButtons);
        issue.Children.Add(new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var right = new StackPanel(); right.Children.Add(KeyUi.Text("KeysLocalSecretHelp", true)); right.Children.Add(_code); right.Children.Add(_details);
        _saved.Content = Locale.T("KeysSavedCopy"); _saved.Checked += (_, _) => Controls(); _saved.Unchecked += (_, _) => Controls(); right.Children.Add(_saved);
        var secretButtons = new WrapPanel(); _copy = KeyUi.Button("KeysCopy", (_, _) => { try { Clipboard.SetText(_code.Text); _status.Text = Locale.T("KeysCopied"); } catch (Exception) { _status.Text = Locale.T("KeysCopyFailed"); } });
        _next = KeyUi.Button("KeysNew", (_, _) => ForgetCompleted()); secretButtons.Children.Add(_copy); secretButtons.Children.Add(_next); right.Children.Add(secretButtons);
        var rightScroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetColumn(rightScroll, 1); issue.Children.Add(rightScroll);
        tabs.Items.Add(new TabItem { Header = Locale.T("KeysCreateTab"), Content = issue });
        var manage = new Grid { Margin = new Thickness(12) };
        foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto }) manage.RowDefinitions.Add(new() { Height = h });
        var readButtons = new WrapPanel(); _refresh = KeyUi.Button("Refresh", async (_, _) => await WorkAsync(() => LoadListAsync(true)));
        _more = KeyUi.Button("More", async (_, _) => await WorkAsync(() => LoadListAsync(false))); readButtons.Children.Add(_refresh); readButtons.Children.Add(_more); manage.Children.Add(readButtons);
        foreach (var (title, property, width) in new[] { ("KeysSuffix", "Suffix", 1d), ("SubscriptionPlan", "Plan", 1d), ("AdminDays", "Days", .6), ("SubscriptionStatus", "Status", 1d), ("KeysCustomer", "Customer", 2d), ("KeysClaimExpiry", "ClaimExpiry", 1.5) })
        {
            var style = new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap)); style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(4, 6, 4, 6)));
            _list.Columns.Add(new DataGridTextColumn { Header = Locale.T(title), Binding = new Binding(property) { Mode = BindingMode.OneWay }, Width = new DataGridLength(width, DataGridLengthUnitType.Star), ElementStyle = style });
        }
        _list.ItemsSource = _rows; _list.SelectionChanged += (_, _) =>
        {
            _revokeReason.Clear();
            _selected.Text = _list.SelectedItem is ActivationKeyRow row ? row.Value.Note + "\n" + Locale.T("KeysIssuedBy") + ": " + row.Value.CreatedByEmail +
                "\n" + Locale.T("KeysRedeemedBy") + ": " + (row.Value.RedeemedByEmail ?? "—") +
                (row.Value.RevokedAt is null ? "" : "\n" + Locale.T("KeysRevocation") + ": " + row.Value.RevokedByEmail + " · " + row.Value.RevokeNote) : "";
            Controls();
        };
        Grid.SetRow(_list, 1); manage.Children.Add(_list); Grid.SetRow(_selected, 2); manage.Children.Add(_selected);
        var revokeInput = new StackPanel(); KeyUi.Field(revokeInput, "KeysRevokeReason", _revokeReason); Grid.SetRow(revokeInput, 3); manage.Children.Add(revokeInput);
        _revoke = KeyUi.Button("KeysRevoke", async (_, _) => await RevokeAsync()); Grid.SetRow(_revoke, 4); _revoke.HorizontalAlignment = HorizontalAlignment.Left; manage.Children.Add(_revoke);
        tabs.Items.Add(new TabItem { Header = Locale.T("KeysManageTab"), Content = manage });
        Grid.SetRow(_status, 2); layout.Children.Add(_status); Content = layout;
        Loaded += async (_, _) => await WorkAsync(async () =>
        {
            _draft = _journal.Load(); RestoreFields();
            if (_draft is not null) await ResolveIssueAsync(false);
            await LoadListAsync(true);
        });
        Closed += (_, _) => _stop.Cancel(); Controls();
    }
    private void RestoreFields()
    {
        if (_draft is not { } d) return;
        _plan.Text = d.PlanCode; _days.Text = d.Days.ToString(CultureInfo.InvariantCulture); _claimDays.Text = d.ClaimDays.ToString(CultureInfo.InvariantCulture);
        _reason.Text = d.Note; _bound.IsChecked = d.RestrictedCustomerId is not null;
        _bound.Content = Locale.T("KeysRestrictCustomer") + "\n" + (d.RestrictedCustomerId?.ToString("D") ?? Locale.T("KeysAnyCustomer"));
    }
    private void Controls()
    {
        bool edit = !_busy && !_broken && !_denied;
        _fields.IsEnabled = edit && _draft is null;
        _create.IsEnabled = edit && _draft is null; _retry.IsEnabled = edit && _draft is not null && !_confirmed;
        _copy.IsEnabled = edit && _confirmed; _saved.IsEnabled = edit && _confirmed;
        _next.IsEnabled = edit && _confirmed && _saved.IsChecked == true;
        _refresh.IsEnabled = _list.IsEnabled = !_busy && !_denied; _more.IsEnabled = !_busy && !_denied && _cursor is not null;
        bool revocable = (_list.SelectedItem as ActivationKeyRow)?.Value.Status is "available" or "expired";
        _revoke.IsEnabled = _revokeReason.IsEnabled = edit && revocable;
    }
    private async Task WorkAsync(Func<Task> work)
    {
        if (_busy) return; _busy = true; _status.Text = Locale.T("Working"); Controls();
        try { await work(); if (_status.Text == Locale.T("Working")) _status.Text = Locale.T("Ready"); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (e is ConnectException { Code: "KEY_LOCAL_SAVE_FAILED" }) _broken = true;
            if (e is ConnectException { Code: "ADMIN_REQUIRED" }) { _denied = true; _code.Clear(); _rows.Clear(); }
            if (_draft is null && !_broken) { try { _draft = _journal.Load(); RestoreFields(); } catch (Exception) { _broken = true; } }
            _status.Text = e is ConnectException { Code: "IDEMPOTENCY_MISMATCH" } ? Locale.T("KeysMismatch") : Locale.Error(e);
        }
        finally { _busy = false; Controls(); }
    }
    private async Task CreateAsync() => await WorkAsync(async () =>
    {
        if (!int.TryParse(_days.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days) ||
            !int.TryParse(_claimDays.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int claimDays)) throw new ConnectException("KEY_INPUT_INVALID");
        var draft = new IssueActivationKey(Guid.NewGuid(), ActivationKeyCode.Generate(), days, _plan.Text.Trim(), claimDays,
            _bound.IsChecked == true ? _customer : null, _reason.Text.Trim());
        ActivationKeyCode.Validate(draft); _journal.Save(draft); _draft = draft; _confirmed = false; Controls();
        await ResolveIssueAsync(true); await LoadListAsync(true);
    });
    private async Task ResolveIssueAsync(bool send)
    {
        if (_draft is not { } draft) return;
        var result = await _client.IssueAsync(draft, checkOnly: !send, ct: _stop.Token);
        _confirmed = result.Found;
        if (!result.Found) { _status.Text = Locale.T("KeysIssuePending"); return; }
        _bound.Content = Locale.T("KeysRestrictCustomer") + "\n" + (result.Key!.RestrictedEmail ?? Locale.T("KeysAnyCustomer"));
        _code.Text = draft.Key; _details.Text = Locale.T("AdminDays") + ": " + draft.Days + " · " + draft.PlanCode + "\n" +
            Locale.T("KeysClaimExpiry") + ": " + result.Key!.ClaimExpiresAt.ToLocalTime().ToString("g") + "\n" + Locale.T("SubscriptionStatus") + ": " + Locale.T("key.status." + result.Key.Status);
        _status.Text = Locale.T(result.Applied ? "KeysCreated" : "KeysRecovered");
    }
    private void ForgetCompleted()
    {
        if (_busy || !_confirmed || _saved.IsChecked != true || _draft is null) return;
        try
        {
            _journal.Clear(_draft.Id); _draft = null; _confirmed = false; _saved.IsChecked = false; _code.Clear(); _details.Text = ""; _reason.Clear();
            _bound.IsChecked = _customer is not null; _bound.Content = Locale.T("KeysRestrictCustomer") + "\n" + (_customerEmail ?? Locale.T("KeysAnyCustomer"));
            _status.Text = Locale.T("Ready");
        }
        catch (Exception e) { _broken = true; _status.Text = Locale.Error(e); }
        Controls();
    }
    private async Task LoadListAsync(bool reset)
    {
        Guid? selected = (_list.SelectedItem as ActivationKeyRow)?.Value.Id;
        var page = await _client.ListAsync(reset ? null : _cursor, _stop.Token);
        if (reset) _rows.Clear(); foreach (var item in page.Items) if (!_rows.Any(r => r.Value.Id == item.Id)) _rows.Add(new(item));
        _cursor = page.NextCursor; _list.SelectedItem = _rows.FirstOrDefault(r => r.Value.Id == selected);
    }
    private async Task RevokeAsync()
    {
        if (_list.SelectedItem is not ActivationKeyRow row) return;
        string note = _revokeReason.Text.Trim();
        await WorkAsync(async () =>
        {
            await _client.RevokeAsync(new(row.Value.Id, note), _stop.Token); await LoadListAsync(true);
            _status.Text = Locale.T("KeysRevoked");
        });
    }
}

public sealed class RedeemActivationKeyWindow : Window
{
    private readonly ActivationKeyClient _client;
    private readonly KeyOperationJournal<RedeemActivationKey> _journal;
    private readonly CancellationTokenSource _stop = new();
    private readonly TextBox _key = new() { MaxLength = 200, TextWrapping = TextWrapping.Wrap, MinHeight = 85, FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
    private readonly Button _activate, _retry, _cancel;
    private RedeemActivationKey? _pending;
    private bool _busy, _broken;
    public RedeemActivationKeyWindow(ActivationKeyClient client, Uri server, Guid owner)
    {
        _client = client; _journal = new(KeyUi.JournalDirectory, server, owner, "key-redeem", new WindowsAdminJournalProtection(), x => x.ClientRequestId, ActivationKeyCode.Validate);
        Title = "NCS Connect · " + Locale.T("KeysActivate"); KeyUi.Size(this, 660, 520);
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = Locale.T("KeysActivate"), FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(KeyUi.Text("KeysRedeemHelp", true)); KeyUi.Field(panel, "KeysCode", _key); panel.Children.Add(_status);
        var buttons = new WrapPanel();
        _activate = KeyUi.Button("KeysActivate", async (_, _) => await WorkAsync(async () =>
        {
            var draft = new RedeemActivationKey(Guid.NewGuid(), ActivationKeyCode.Normalize(_key.Text));
            ActivationKeyCode.Validate(draft); _journal.Save(draft); _pending = draft; Controls(); await ResolveAsync(true, false);
        }));
        _retry = KeyUi.Button("Retry", async (_, _) => await WorkAsync(() => ResolveAsync(true, false)));
        _cancel = KeyUi.Button("KeysCancelPending", async (_, _) => await WorkAsync(() => ResolveAsync(false, true)));
        buttons.Children.Add(_activate); buttons.Children.Add(_retry); buttons.Children.Add(_cancel);
        buttons.Children.Add(KeyUi.Button("Close", (_, _) => Close())); panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Loaded += async (_, _) => await WorkAsync(async () => { _pending = _journal.Load(); if (_pending is not null) { _key.Text = _pending.Key; await ResolveAsync(false, false); } });
        Closed += (_, _) => _stop.Cancel(); Controls();
    }
    private void Controls()
    {
        _key.IsReadOnly = _pending is not null || _busy || _broken;
        _activate.IsEnabled = !_busy && !_broken && _pending is null;
        _retry.IsEnabled = _cancel.IsEnabled = !_busy && !_broken && _pending is not null;
    }
    private async Task WorkAsync(Func<Task> work)
    {
        if (_busy) return; _busy = true; _status.Text = Locale.T("Working"); Controls();
        try { await work(); if (_status.Text == Locale.T("Working")) _status.Text = ""; }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (e is ConnectException { Code: "KEY_LOCAL_SAVE_FAILED" }) _broken = true;
            if (_pending is null && !_broken) { try { _pending = _journal.Load(); if (_pending is not null) _key.Text = _pending.Key; } catch (Exception) { _broken = true; } }
            _status.Text = e is ConnectException { Code: "IDEMPOTENCY_MISMATCH" } ? Locale.T("KeysMismatch") : Locale.Error(e);
        }
        finally { _busy = false; Controls(); }
    }
    private async Task ResolveAsync(bool send, bool cancel)
    {
        if (_pending is not { } draft) return;
        var lookup = await _client.RedemptionStatusAsync(draft.ClientRequestId, _stop.Token);
        KeyRedemptionResult? result = lookup.Found ? lookup.Result : send || cancel ? await _client.RedeemAsync(draft, cancel, _stop.Token) : null;
        if (result is null) { _status.Text = Locale.T("KeysRedeemPending"); return; }
        _journal.Clear(draft.ClientRequestId); _pending = null; _key.Clear();
        _status.Text = result.Succeeded ? Locale.T(result.Applied ? "KeysActivated" : "KeysAlreadyActivated") :
            Locale.T(result.Code == "IDEMPOTENCY_MISMATCH" ? "KeysMismatch" : result.Code ?? "SERVICE_UNAVAILABLE");
    }
}
