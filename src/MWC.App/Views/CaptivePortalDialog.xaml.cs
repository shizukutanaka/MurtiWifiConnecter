using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using Microsoft.Extensions.DependencyInjection;
using MWC.App.Services;
using MWC.Core.Abstractions;

namespace MWC.App.Views;

public partial class CaptivePortalDialog : Window
{
    // NCSI のリダイレクト検査 URL。埋め込み描画はせず、利用者の既定ブラウザに
    // 開かせることでポータル側のリダイレクト先をブラウザの最新の保護機能に委ねる。
    private const string CaptiveProbe = "http://www.msftconnecttest.com/redirect";

    private readonly Guid? _adapterId;
    private readonly IConnectivityChecker _connectivity;
    private bool _internetVerified;

    public CaptivePortalDialog(string ssid, Guid? adapterId = null)
        : this(ssid, adapterId, App.Host.Services.GetRequiredService<IConnectivityChecker>())
    {
    }

    internal CaptivePortalDialog(string ssid, Guid? adapterId, IConnectivityChecker connectivity)
    {
        InitializeComponent();
        _adapterId    = adapterId;
        _connectivity = connectivity;
        SsidLabel.Text = ssid;
        UrlBox.Text    = CaptiveProbe;
    }

    private void OnOpenExternal(object sender, RoutedEventArgs e)
    {
        // BrowserLauncher 側が http/https の絶対 URI のみに限定する。
        // URL は定数であり、ログにも URL を残さない。
        StatusLabel.Text = BrowserLauncher.OpenHttp(CaptiveProbe)
            ? MWC.App.Resources.L.Get("Captive_BrowserInstructions")
            : MWC.App.Resources.L.Get("Captive_BrowserOpenFailed");
    }

    private async void OnCheckConnection(object sender, RoutedEventArgs e)
    {
        CheckConnectionButton.IsEnabled = false;
        OpenPortalButton.IsEnabled      = false;
        StatusLabel.Text = MWC.App.Resources.L.Get("Progress_CheckInternet");

        try
        {
            // 接続直後と同じアダプターにプローブを束縛し、別アダプター経由の
            // 疎通をポータル認証完了と誤判定しないようにする。
            var status = await _connectivity.CheckAsync(_adapterId);
            if (status.HasInternet)
            {
                _internetVerified = true;
                StatusLabel.Text  = MWC.App.Resources.L.Get("Captive_InternetOk");
                CloseButton.Content = MWC.App.Resources.L.CaptiveDone;
                AutomationProperties.SetName(CloseButton, MWC.App.Resources.L.CaptiveDone);
                CloseButton.Focus();
            }
            else
            {
                StatusLabel.Text = status.CaptivePortalDetected
                    ? MWC.App.Resources.L.Get("Notify_CaptivePortal")
                    : MWC.App.Resources.L.Get("Notify_NoInternet");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException)
        {
            // IConnectivityChecker は通常失敗を status で返すが、async void イベント
            // ハンドラから例外を逃がさないよう契約違反もここで記録して握る。
            Serilog.Log.Warning(ex, "Captive portal connectivity recheck failed");
            StatusLabel.Text = MWC.App.Resources.L.Get("Notify_NoInternet");
        }
        finally
        {
            CheckConnectionButton.IsEnabled = true;
            OpenPortalButton.IsEnabled      = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        if (_internetVerified)
            DialogResult = true;
        Close();
    }
}
