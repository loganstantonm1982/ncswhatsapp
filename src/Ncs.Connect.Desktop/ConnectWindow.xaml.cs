using System.Windows;
using Ncs.Connect.Core;
namespace Ncs.Connect.Desktop;
public partial class ConnectWindow:Window
{
    private readonly InboxClient _client;private readonly CancellationTokenSource _stop=new();
    public ConnectionView? Connection{get;private set;}
    public ConnectWindow(InboxClient client)
    { _client=client;InitializeComponent();MaxHeight=SystemParameters.WorkArea.Height;Closed+=(_,_)=>{_stop.Cancel();TokenBox.Clear();AppSecretBox.Clear();}; }
    private void CancelClicked(object sender,RoutedEventArgs e)=>Close();
    private async void SaveClicked(object sender,RoutedEventArgs e)
    {
        SaveButton.IsEnabled=false;Status.Text=Locale.T("Working");
        try
        {
            Connection=await _client.ConnectAsync(new(NameBox.Text.Trim(),WabaBox.Text.Trim(),PhoneBox.Text.Trim(),TokenBox.Password,AppIdBox.Text.Trim(),AppSecretBox.Password),_stop.Token);
            TokenBox.Clear();AppSecretBox.Clear();DialogResult=true;
        }
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
        catch(Exception ex){Status.Text=Locale.Error(ex);}
        finally{SaveButton.IsEnabled=true;}
    }
}
