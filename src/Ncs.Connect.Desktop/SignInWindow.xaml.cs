using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Ncs.Connect.Core;

namespace Ncs.Connect.Desktop;
public static class Network
{
    public static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
}
public partial class SignInWindow : Window
{
    private readonly CancellationTokenSource _stop = new(); private bool _entered;
    public SignInWindow()
    {
        InitializeComponent(); ServerBox.Text=Preferences.Current.ServerUrl;
        Languages.SelectedIndex=Preferences.Current.Language=="zh-CN"?1:0;
        MaxHeight=SystemParameters.WorkArea.Height; MaxWidth=SystemParameters.WorkArea.Width;
        Closed+=(_,_)=>{_stop.Cancel();if(!_entered) Application.Current.Shutdown();};
    }
    private void LanguageChanged(object sender,SelectionChangedEventArgs e)
    { if(Languages is not null) Locale.Apply(Languages.SelectedIndex==1?"zh-CN":"en"); }
    private async void SignInClicked(object sender,RoutedEventArgs e)
    {
        SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=false; Status.Text=Locale.T("Working");
        try
        {
            Uri server=InboxClient.ValidateServer(ServerBox.Text);
            var config=await InboxClient.ConfigurationAsync(Network.Http,server,_stop.Token);
            var session=new SupabaseSession(Network.Http,config);
            await session.SignInAsync(EmailBox.Text.Trim(),PasswordBox.Password,_stop.Token);
            PasswordBox.Clear();
            Preferences.Current.ServerUrl=server.AbsoluteUri;Preferences.Current.Save();
            var window=new MainWindow(new InboxClient(Network.Http,server,session),session,server);
            Application.Current.MainWindow=window;_entered=true;window.Show();Close();
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){ }
        catch(Exception ex){Status.Text=Locale.Error(ex);}
        finally{SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=true;}
    }
    private async void ForgotPasswordClicked(object sender, RoutedEventArgs e)
    {
        SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=false; Status.Text=Locale.T("Working");
        try
        {
            Uri server=InboxClient.ValidateServer(ServerBox.Text);
            var config=await InboxClient.ConfigurationAsync(Network.Http,server,_stop.Token);
            var dialog=new PasswordRecoveryWindow(new PasswordRecoveryClient(Network.Http,config),EmailBox.Text.Trim()){Owner=this};
            dialog.ShowDialog();
            EmailBox.Text=dialog.Email; PasswordBox.Clear();
            Status.Text=dialog.PasswordChanged?Locale.T("RecoveryCompleted"):"";
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception error){Status.Text=Locale.Error(error);}
        finally{SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=true;}
    }
    private async void CreateAccountClicked(object sender, RoutedEventArgs e)
    {
        SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=false; Status.Text=Locale.T("Working");
        try
        {
            Uri server=InboxClient.ValidateServer(ServerBox.Text);
            var config=await InboxClient.ConfigurationAsync(Network.Http,server,_stop.Token);
            var dialog=new RegistrationWindow(new RegistrationClient(Network.Http,config),EmailBox.Text.Trim()){Owner=this};
            dialog.ShowDialog();
            EmailBox.Text=dialog.Email; PasswordBox.Clear();
            Status.Text=dialog.EmailVerified?Locale.T("RegistrationVerified"):"";
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception error){Status.Text=Locale.Error(error);}
        finally{SignInButton.IsEnabled=ForgotPasswordButton.IsEnabled=CreateAccountButton.IsEnabled=true;}
    }
}
