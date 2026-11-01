using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.AspNetCore.SignalR.Client;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;
public sealed record MessageItem(MessageView Value)
{
    public string Content=>Value.Content; public string Direction=>Value.Direction;
    public string Details=>Locale.T("state."+Value.State)+" · "+Value.CreatedAt.ToLocalTime().ToString("g");
}
public partial class MainWindow:Window
{
    private readonly InboxClient _api;private readonly SupabaseSession _session;private readonly Uri _server;
    private readonly ObservableCollection<ConnectionView> _accounts=[];
    private readonly ObservableCollection<ConversationView> _chats=[];
    private readonly ObservableCollection<MessageItem> _messages=[];
    private readonly CancellationTokenSource _stop=new();private readonly SemaphoreSlim _refresh=new(1,1);
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromSeconds(30)};
    private HubConnection? _hub;private Guid? _accountCursor;private bool _loading,_keepAtEnd=true,_loggingOut;
    private readonly Dictionary<Guid,QueueTextRequest> _pending=[];
    private readonly Dictionary<Guid,string> _drafts=[];
    private Guid? _activeConversation; private int _chatOffset;
    public MainWindow(InboxClient api,SupabaseSession session,Uri server)
    {
        _api=api;_session=session;_server=server;InitializeComponent();
        AccountList.ItemsSource=_accounts;ConversationList.ItemsSource=_chats;MessageList.ItemsSource=_messages;
        Languages.SelectedIndex=Preferences.Current.Language=="zh-CN"?1:0;UserLabel.Text=session.User?.Email;
        var area=SystemParameters.WorkArea;Width=Math.Min(1320,area.Width);Height=Math.Min(820,area.Height);
        MinWidth=Math.Min(920,area.Width);MinHeight=Math.Min(620,area.Height);
        MessageList.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>
        {if(e.OriginalSource is ScrollViewer s && e.ExtentHeightChange==0)_keepAtEnd=s.VerticalOffset+s.ViewportHeight>=s.ExtentHeight-1;}));
        Loaded+=async(_,_)=>{await RunAsync(async()=>{await AccountsAsync(true);await StartLiveAsync();await LoadAdminAccessAsync();});_timer.Start();};
        _timer.Tick+=async(_,_)=>await RefreshSafeAsync();
        Closed+=(_,_)=>{_stop.Cancel();_timer.Stop();if(_hub is not null)_= _hub.DisposeAsync();if(!_loggingOut)Application.Current.Shutdown();};
    }
    private async Task RunAsync(Func<Task> work)
    {
        try{Status.Text=Locale.T("Working");await work();if(Status.Text==Locale.T("Working"))Status.Text=Locale.T("Ready");}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception e){Status.Text=Locale.Error(e);}
    }
    private async Task AccountsAsync(bool reset)
    {
        var selected=(AccountList.SelectedItem as ConnectionView)?.Id;
        var page=await _api.ConnectionsAsync(reset?null:_accountCursor,_stop.Token);
        _loading=true;
        try
        {
            if(reset)_accounts.Clear();
            foreach(var a in page)if(!_accounts.Any(x=>x.Id==a.Id))_accounts.Add(a);
            if(page.Length>0)_accountCursor=page[^1].Id;
            MoreAccountsButton.IsEnabled=page.Length==100;
            AccountList.SelectedItem=_accounts.FirstOrDefault(a=>a.Id==selected)??_accounts.FirstOrDefault();
        }
        finally{_loading=false;}
        await ChatsAsync(true);
    }
    private async Task ChatsAsync(bool reset)
    {
        if(AccountList.SelectedItem is not ConnectionView account){_chats.Clear();_messages.Clear();return;}
        var previous=ConversationList.SelectedItem as ConversationView;
        if(previous?.ConnectionId!=account.Id)previous=null;
        Guid? selected=previous?.Id;
        var page=await _api.ConversationsAsync(account.Id,reset?0:_chatOffset,_stop.Token);
        if((AccountList.SelectedItem as ConnectionView)?.Id!=account.Id)return;
        _loading=true;
        try
        {
            if(reset)_chats.Clear();
            foreach(var c in page)if(!_chats.Any(x=>x.Id==c.Id))_chats.Add(c);
            _chatOffset=(reset?0:_chatOffset)+page.Length;
            // Keep the active conversation even if a newer conversation pushes it past the first page.
            if(previous is not null&&!_chats.Any(c=>c.Id==previous.Id))_chats.Add(previous);
            MoreChatsButton.IsEnabled=page.Length==50;
            ConversationList.SelectedItem=_chats.FirstOrDefault(c=>c.Id==selected)??_chats.FirstOrDefault();
        }
        finally{_loading=false;}
        bool changed=selected!=(ConversationList.SelectedItem as ConversationView)?.Id;
        await MessagesAsync(changed||_messages.Count==0);
    }
    private async Task MessagesAsync(bool reset)
    {
        if(ConversationList.SelectedItem is not ConversationView conversation){SwitchConversation(null);ChatTitle.Text=Locale.T("ChooseChat");return;}
        if(_activeConversation!=conversation.Id){SwitchConversation(conversation);reset=true;}
        ChatTitle.Text=conversation.RemoteName+" · "+conversation.RemoteId;
        if(reset)_messages.Clear();
        var page=await _api.MessagesAsync(conversation.Id,ct:_stop.Token);
        if((ConversationList.SelectedItem as ConversationView)?.Id!=conversation.Id)return;
        if(!reset && _messages.Count>0)
        {
            long after=_messages.Max(m=>m.Value.Seq);
            while(true)
            {
                var extra=await _api.MessagesAsync(conversation.Id,after:after,ct:_stop.Token);
                if((ConversationList.SelectedItem as ConversationView)?.Id!=conversation.Id)return;
                foreach(var item in extra)Upsert(item);
                if(extra.Length<100)break;after=extra[^1].Seq;
            }
        }
        foreach(var item in page.OrderBy(m=>m.Seq))Upsert(item);
        OlderButton.IsEnabled=page.Length==100;
        if(_keepAtEnd&&_messages.Count>0)MessageList.ScrollIntoView(_messages[^1]);
    }
    private void SwitchConversation(ConversationView? conversation)
    {
        if(_activeConversation==conversation?.Id)return;
        if(_activeConversation is {} old)_drafts[old]=Composer.Text;
        _activeConversation=conversation?.Id;_messages.Clear();_keepAtEnd=true;
        QueueTextRequest? pending=conversation is null?null:_pending.GetValueOrDefault(conversation.Id);
        Composer.Text=pending?.Content??(conversation is null?"":_drafts.GetValueOrDefault(conversation.Id,""));
        Composer.IsReadOnly=pending is not null;
        SendButton.IsEnabled=conversation is not null;
        SendButton.Content=Locale.T(pending is null?"Send":"Retry");
    }
    private void Upsert(MessageView message)
    {
        int old=-1;for(int i=0;i<_messages.Count;i++)if(_messages[i].Value.Id==message.Id){old=i;break;}
        if(old>=0){_messages[old]=new(message);return;}
        int index=0;while(index<_messages.Count&&_messages[index].Value.Seq<message.Seq)index++;
        _messages.Insert(index,new(message));
    }
    private async Task RefreshSafeAsync()
    {
        if(!await _refresh.WaitAsync(0))return;
        try{await RunAsync(()=>ChatsAsync(true));}finally{_refresh.Release();}
    }
    private async Task StartLiveAsync()
    {
        _hub=new HubConnectionBuilder().WithUrl(new Uri(_server,"inbox"),o=>o.AccessTokenProvider=async()=>await _session.AccessTokenAsync(_stop.Token))
            .WithAutomaticReconnect().Build();
        _hub.On("changed",()=>Dispatcher.InvokeAsync(RefreshSafeAsync).Task.Unwrap());
        _hub.Reconnecting+=_=>Dispatcher.InvokeAsync(()=>Status.Text=Locale.T("Reconnecting")).Task;
        _hub.Reconnected+=_=>Dispatcher.InvokeAsync(RefreshSafeAsync).Task.Unwrap();
        _hub.Closed+=_=>Dispatcher.InvokeAsync(()=>Status.Text=Locale.T("Offline")).Task;
        try{await _hub.StartAsync(_stop.Token);Status.Text=Locale.T("Online");}
        catch(Exception e) when(e is not OperationCanceledException){Status.Text=Locale.T("Offline");}
    }
    private void LanguageChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Languages is null)return;Locale.Apply(Languages.SelectedIndex==1?"zh-CN":"en");
        if(MessageList is not null)MessageList.Items.Refresh();
        if(Status is not null)Status.Text=Locale.T("Ready");
        Preferences.Current.Save();
    }
    private async void AccountChanged(object sender,SelectionChangedEventArgs e)
    {if(!_loading){SwitchConversation(null);await RunAsync(()=>ChatsAsync(true));}}
    private async void ConversationChanged(object sender,SelectionChangedEventArgs e)
    {if(!_loading){_keepAtEnd=true;await RunAsync(()=>MessagesAsync(true));}}
    private async void RefreshClicked(object sender,RoutedEventArgs e)
    {await RunAsync(LoadAdminAccessAsync);await RefreshSafeAsync();}
    private async void MoreAccountsClicked(object sender,RoutedEventArgs e)=>await RunAsync(()=>AccountsAsync(false));
    private async void MoreChatsClicked(object sender,RoutedEventArgs e)=>await RunAsync(()=>ChatsAsync(false));
    private void SubscriptionClicked(object sender,RoutedEventArgs e) =>
        new SubscriptionWindow(new SubscriptionClient(Network.Http,_server,_session),new ActivationKeyClient(Network.Http,_server,_session),_server,_session.User?.Id,new OrdersClient(Network.Http,_server,_session)){Owner=this}.ShowDialog();
    private void AccountSecurityClicked(object sender,RoutedEventArgs e) =>
        new AccountSecurityWindow(_session){Owner=this}.ShowDialog();
    private async Task LoadAdminAccessAsync()
    {
        AdministrationButton.Visibility=Visibility.Collapsed;
        var access=await new AdministrationClient(Network.Http,_server,_session).AccessAsync(_stop.Token);
        AdministrationButton.Visibility=access.IsAdmin?Visibility.Visible:Visibility.Collapsed;
    }
    private async void AdministrationClicked(object sender,RoutedEventArgs e)=>await RunAsync(async()=>
    {
        var client=new AdministrationClient(Network.Http,_server,_session);
        if(!(await client.AccessAsync(_stop.Token)).IsAdmin)throw new ConnectException("ADMIN_REQUIRED",403);
        if(new AccountSecurityWindow(_session,requireVerification:true){Owner=this}.ShowDialog()!=true)return;
        new AdministrationWindow(client,_server,_session.User?.Id??throw new ConnectException("AUTH_REQUIRED",401),new ActivationKeyClient(Network.Http,_server,_session),new OrdersClient(Network.Http,_server,_session)){Owner=this}.ShowDialog();
        await LoadAdminAccessAsync();
    });
    private void ConnectClicked(object sender,RoutedEventArgs e)
    {
        var dialog=new ConnectWindow(_api){Owner=this};
        if(dialog.ShowDialog()==true&&dialog.Connection is {} connection)
        {
            var old=_accounts.FirstOrDefault(a=>a.Id==connection.Id);if(old is not null)_accounts.Remove(old);
            _accounts.Add(connection);AccountList.SelectedItem=connection;Status.Text=Locale.T("Saved");
        }
    }
    private async void DisconnectClicked(object sender,RoutedEventArgs e)
    {
        if(AccountList.SelectedItem is not ConnectionView a)return;
        if(MessageBox.Show(this,Locale.T("ConfirmDisconnect"),"NCS Connect",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        await RunAsync(async()=>{await _api.DisconnectAsync(a.Id,_stop.Token);await AccountsAsync(true);Status.Text=Locale.T("DisconnectDone");});
    }
    private async void WebhookClicked(object sender,RoutedEventArgs e)
    {
        if(AccountList.SelectedItem is not ConnectionView a)return;
        await RunAsync(async()=>
        {
            var config=await _api.WebhookAsync(a.Id,_stop.Token);
            var panel=new StackPanel{Margin=new Thickness(24)};
            panel.Children.Add(new TextBlock{Text=Locale.T("WebhookHelp"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,16)});
            panel.Children.Add(new TextBlock{Text=Locale.T("Callback")});panel.Children.Add(new TextBox{Text=config.CallbackUrl,IsReadOnly=true});
            panel.Children.Add(new TextBlock{Text=Locale.T("VerifyToken")});panel.Children.Add(new TextBox{Text=config.VerifyToken,IsReadOnly=true});
            new Window{Owner=this,Title=Locale.T("Webhook"),Content=panel,Width=640,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
        });
    }
    private async void OlderClicked(object sender,RoutedEventArgs e)
    {
        if(ConversationList.SelectedItem is not ConversationView c||_messages.Count==0)return;
        await RunAsync(async()=>
        {
            var anchor=_messages[0];var page=await _api.MessagesAsync(c.Id,before:anchor.Value.Seq,ct:_stop.Token);
            if((ConversationList.SelectedItem as ConversationView)?.Id!=c.Id)return;
            foreach(var m in page.OrderBy(m=>m.Seq))Upsert(m);OlderButton.IsEnabled=page.Length==100;MessageList.ScrollIntoView(anchor);
        });
    }
    private async void SendClicked(object sender,RoutedEventArgs e)
    {
        if(ConversationList.SelectedItem is not ConversationView c)return;
        SendButton.IsEnabled=false;
        await RunAsync(async()=>
        {
            var request=_pending.GetValueOrDefault(c.Id);
            if(request is null){MessagingRules.ValidateText(Composer.Text);request=new(c.Id,Composer.Text,Guid.NewGuid());_pending[c.Id]=request;}
            Composer.IsReadOnly=true;
            try{await _api.SendAsync(request,_stop.Token);}
            catch(ConnectException ex) when(ex.Code is "TEMPLATE_REQUIRED" or "TEXT_INVALID" or "CONNECTION_UNAVAILABLE" or
                "SUBSCRIPTION_REQUIRED" or "SUBSCRIPTION_EXPIRED" or "SUBSCRIPTION_SUSPENDED")
            {
                _pending.Remove(c.Id);
                if((ConversationList.SelectedItem as ConversationView)?.Id==c.Id)Composer.IsReadOnly=false;
                throw;
            }
            _pending.Remove(c.Id);_drafts.Remove(c.Id);
            if((ConversationList.SelectedItem as ConversationView)?.Id==c.Id)
            {Composer.Clear();Composer.IsReadOnly=false;_keepAtEnd=true;await MessagesAsync(false);}
            Status.Text=Locale.T("Queued");
        });
        if((ConversationList.SelectedItem as ConversationView)?.Id==c.Id)
        {SendButton.IsEnabled=true;SendButton.Content=Locale.T(_pending.ContainsKey(c.Id)?"Retry":"Send");}
    }
    private async void SignOutClicked(object sender,RoutedEventArgs e)
    {
        SignOutButton.IsEnabled=false;
        try{if(_hub is not null)await _hub.DisposeAsync();await _session.SignOutAsync();}
        catch(Exception){ /* Local session is cleared in SignOutAsync finally. */ }
        _loggingOut=true;var login=new SignInWindow();Application.Current.MainWindow=login;login.Show();Close();
    }
}
