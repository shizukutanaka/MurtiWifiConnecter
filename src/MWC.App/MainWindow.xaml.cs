using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using MWC.App.Resources;
using MWC.App.Services;
using MWC.App.ViewModels;
using MWC.App.Views;
using MWC.Core.Models;
using MWC.Core.Services;

// System.Windows.Forms.KeyEventArgs (WinForms 併用時の global using) と曖昧なため WPF 側に固定
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
namespace MWC.App;

/// <summary>
/// MainWindow — Apple HIG: ウィンドウとイベント受けのみ。
/// すべてのロジックは MainWindowCommands 経由で実行。
/// 前バージョンの 409 行から責務を抽出して削減。
/// </summary>
public partial class MainWindow : Window
{
    private MainWindowCommands?       _cmd;
    private AppUpdateService?         _updater;
    private JumpListService?          _jumpList;
    private NetworkHistoryService?    _history;
    private SystemTrayService?        _tray;

    public MainWindow()
    {
        InitializeComponent();
        Loaded  += OnLoaded;
        Closed  += OnClosed;
        KeyDown += OnKeyDown;
    }

    // ── ライフサイクル ──────────────────────────────
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var svc = App.Host.Services;
            _cmd      = svc.GetRequiredService<MainWindowCommands>();
            _updater  = svc.GetService<AppUpdateService>();
            _jumpList = svc.GetService<JumpListService>();
            _history  = svc.GetService<NetworkHistoryService>();

            // トレイの「メインウィンドウを開く」要求は App 側で一元購読する
            // (ここで二重購読すると前面化処理が 2 回走るため購読しない)

            if (DataContext is not MainViewModel vm) return;
            _tray = svc.GetService<SystemTrayService>();
            await vm.LoadCommand.ExecuteAsync(null);
            vm.PropertyChanged += OnViewModelPropertyChanged;
            UpdateTray(vm);
            UpdateJumpList(vm);
            CheckForUpdatesAsync(vm).Forget();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException)
        {
            MessageBox.Show(MWC.App.Resources.L.Format("Error_Startup", ex.Message), "MWC",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.Dispose();
        }
    }

    private async Task CheckForUpdatesAsync(MainViewModel vm)
    {
        await Task.Delay(3000);
        if (_updater is null) return;
        try
        {
            var r = await _updater.CheckAsync();
            if (r.HasUpdate)
                Dispatcher.Invoke(() => vm.StatusMessage = MWC.App.Resources.L.Format("Status_UpdateAvailable", r.LatestVersion));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException) { Log.Debug(ex, "Background update check failed"); }
    }

    // ── キーボードショートカット ──────────────────────
    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm || _cmd is null) return;
        try
        {
            switch (e.Key, Keyboard.Modifiers)
            {
                case (Key.R,      ModifierKeys.Control):
                    vm.RefreshCommand.ExecuteAsync(null).Forget(); e.Handled = true; break;
                case (Key.F,      ModifierKeys.Control):
                    SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; break;
                case (Key.W,      ModifierKeys.Control):
                    Hide(); e.Handled = true; break;
                case (Key.D,      ModifierKeys.Control):
                    await MainWindowCommands.DisconnectAsync(vm); e.Handled = true; break;
                case (Key.Q,      ModifierKeys.Control):
                    MainWindowCommands.ShowQrCode(vm, this); e.Handled = true; break;
                case (Key.E,      ModifierKeys.Control):
                    vm.StatusMessage = await _cmd.ExportAsync(vm, "csv"); e.Handled = true; break;
                case (Key.K,      ModifierKeys.Control):
                    vm.StatusMessage = await _cmd.MeasureQualityAsync();
                    e.Handled = true; break;
                case (Key.OemComma, ModifierKeys.Control):
                    _cmd.ShowSettings(this, vm); e.Handled = true; break;
                case (Key.M,      ModifierKeys.Control):
                    vm.Filter.ToggleExpertModeCommand.Execute(null); e.Handled = true; break;
                case (Key.A,      ModifierKeys.Control | ModifierKeys.Shift):
                    _cmd.ShowAllAdapters(this); e.Handled = true; break;
                // アダプタータブは TabControl ではなく ListBox なので、Ctrl+Tab は
                // WPF が面倒を見てくれない。F1 ヘルプは以前からこの 2 つを案内していたが
                // ハンドラが無く、押しても何も起きなかった。
                case (Key.Tab,    ModifierKeys.Control):
                    CycleAdapter(vm, +1); e.Handled = true; break;
                case (Key.Tab,    ModifierKeys.Control | ModifierKeys.Shift):
                    CycleAdapter(vm, -1); e.Handled = true; break;
                case (Key.F1,     ModifierKeys.None):
                    _cmd.ShowShortcutHelp(this); e.Handled = true; break;
                case (Key.Escape, ModifierKeys.None) when !string.IsNullOrEmpty(vm.Filter.SearchText):
                    vm.Filter.SearchText = ""; e.Handled = true; break;
                case (Key.Return, ModifierKeys.None) when vm.SelectedAdapter?.Selected is not null:
                    await _cmd.ConnectAsync(vm, this);
                    UpdateJumpList(vm); e.Handled = true; break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException)
        {
            vm.StatusMessage = MWC.App.Resources.L.Format("Error_Operation", ex.Message);
        }
    }

    /// <summary>
    /// アダプタータブを 1 つ送る / 戻す。端では反対側へ回り込む。
    /// 選択が無い状態から進めた場合は先頭が選ばれる。
    /// </summary>
    private static void CycleAdapter(MainViewModel vm, int delta)
    {
        int count = vm.Adapters.Count;
        if (count < 2) return;

        // ローカルに退避してから判定する。プロパティのまま三項演算子に渡すと
        // null 許容フロー解析が false 分岐で非 null と見なさず CS8604 になり得る。
        // このリポジトリは TreatWarningsAsErrors=true なので警告はビルド失敗と同義。
        var selected = vm.SelectedAdapter;
        int current = selected is null ? -1 : vm.Adapters.IndexOf(selected);
        int next = ((current + delta) % count + count) % count;   // 負の剰余を正に畳む
        vm.SelectedAdapter = vm.Adapters[next];
    }

    // ── ⋯ オーバーフローメニュー ──────────────────────
    private void OnOverflowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu is ContextMenu cm)
        {
            cm.PlacementTarget = btn;
            cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            cm.IsOpen = true;
        }
    }

    // ── イベントハンドラ(Commandsへ委譲) ─────────────
    internal async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        await AsyncEventHelper.SafeRunAsync(null, "OnConnectClick", async () =>
        {
            if (DataContext is not MainViewModel vm || _cmd is null) return;
            await _cmd.ConnectAsync(vm, this);
            UpdateJumpList(vm);
        });
    }

    internal void OnShowQrClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) MainWindowCommands.ShowQrCode(vm, this);
    }

    private void OnCopySsid(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) _cmd?.CopySsid(vm);
    }

    private void OnPinNetwork(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) _cmd?.PinNetwork(vm);
    }

    private void OnHideNetwork(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) _cmd?.HideNetwork(vm);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) _cmd?.ShowSettings(this, vm);
    }

    internal async void OnProfileManagerClick(object sender, RoutedEventArgs e)
    {
        await AsyncEventHelper.SafeRunAsync(null, "OnProfileManagerClick", async () =>
        {
            if (DataContext is MainViewModel vm && _cmd is not null)
                await _cmd.ShowProfileManagerAsync(vm, this);
        });
    }

    internal async void OnMeasureQualityClick(object sender, RoutedEventArgs e)
    {
        await AsyncEventHelper.SafeRunAsync(null, "OnMeasureQualityClick", async () =>
        {
            if (DataContext is not MainViewModel vm || _cmd is null) return;
            vm.StatusMessage = L.Get("Status_Scanning");
            vm.StatusMessage = await _cmd.MeasureQualityAsync();
        });
    }

    private void OnAboutClick(object sender, RoutedEventArgs e)
        => MainWindowCommands.ShowAbout(this);

    private void OnExportDiagnostic(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || _cmd is null) return;
        _ = AsyncEventHelper.SafeRunAsync(null, "ExportDiagnostic",
            () => _cmd.ExportDiagnosticAsync(vm, this));
    }

    private void OnAllAdaptersClick(object sender, RoutedEventArgs e)
        => _cmd?.ShowAllAdapters(this);

    // ── 子機(アダプター)固有メニュー ────────────────
    private static AdapterViewModel? GetAdapterFromMenu(object sender)
    {
        if (sender is not MenuItem mi) return null;
        if (mi.Parent is ContextMenu cm && cm.PlacementTarget is FrameworkElement fe)
            return fe.DataContext as AdapterViewModel;
        return null;
    }

    private void OnAdapterPreferencesClick(object sender, RoutedEventArgs e)
    {
        var ad = GetAdapterFromMenu(sender);
        if (ad is null || _cmd is null) return;
        var allAdapters = DataContext is MainViewModel mvm ? mvm.Adapters.ToList() : null;
        var prefs = MainWindowCommands.OpenAdapterPreferences(ad, this, allAdapters);
        if (prefs is not null && DataContext is MainViewModel vm)
            vm.LoadCommand.ExecuteAsync(null).Forget();
    }

    private async void OnAdapterRefreshClick(object sender, RoutedEventArgs e)
    {
        await AsyncEventHelper.SafeRunAsync(null, "OnAdapterRefreshClick", async () =>
        {
            var ad = GetAdapterFromMenu(sender);
            if (ad is null) return;
            await ad.RefreshAsync();
            // After a manual per-adapter refresh, re-sort/filter if this is the active adapter.
            // SafeRefresh() normally does this for the timer path, but context-menu refresh bypasses it.
            if (DataContext is MainViewModel vm && ad == vm.SelectedAdapter)
                vm.Filter.ReapplyFilter();
        });
    }

    private async void OnAdapterDisconnectClick(object sender, RoutedEventArgs e)
    {
        await AsyncEventHelper.SafeRunAsync(null, "OnAdapterDisconnectClick", async () =>
        {
            var ad = GetAdapterFromMenu(sender);
            if (ad is null) return;
            await ad.DisconnectCommand.ExecuteAsync(null);
            if (DataContext is MainViewModel vm)
                vm.StatusMessage = L.StatusDisconnected(ad.DisplayName);
        });
    }

    // ── チャンネルバンド切替 ──────────────────────────
    private void OnBandSelect2_4(object sender, RoutedEventArgs e)
        => ChannelCanvas.BandFilter = WifiBand.Band2_4GHz;
    private void OnBandSelect5(object sender, RoutedEventArgs e)
        => ChannelCanvas.BandFilter = WifiBand.Band5GHz;
    private void OnBandSelect6(object sender, RoutedEventArgs e)
        => ChannelCanvas.BandFilter = WifiBand.Band6GHz;

    // ── トレイ更新 ────────────────────────────────────
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // IsScanning が false に戻った = スキャン完了 → トレイ同期
        if (e.PropertyName == nameof(MainViewModel.IsScanning) &&
            sender is MainViewModel vm && !vm.IsScanning)
        {
            UpdateTray(vm);
        }
    }

    private void UpdateTray(MainViewModel vm)
    {
        if (_tray is null) return;
        var executor = App.Host.Services.GetService<ConnectionExecutor>();
        if (executor is null) return;

        // UI スレッドでスナップショットを取得 (ObservableCollection は UI スレッド専用)
        var models = vm.Adapters
            .Select(a => new AdapterMenuModel(a.Id, a.Name, a.Description, a.ConnectedSsid, a.SourceNetworks))
            .ToList();
        // WifiNetwork record は不変なのでスナップショットはスレッドセーフ
        var networkSnapshot = vm.Adapters.ToDictionary(
            a => a.Id,
            a => (IReadOnlyList<WifiNetwork>)a.SourceNetworks.ToList());

        _tray.UpdateAdapterMenus(
            models,
            async (adapterId, ssid) =>
            {
                // WinForms スレッドからの呼び出し。スナップショットを参照してスレッドセーフに接続
                if (!networkSnapshot.TryGetValue(adapterId, out var nets)) return;
                var net = nets.FirstOrDefault(n => n.Ssid == ssid && n.HasProfile);
                if (net is null) return;
                var result = await executor.ConnectAsync(adapterId, ssid, net.Auth, "", TimeSpan.FromSeconds(20));
                // 接続完了後、UI スレッドでトレイ再同期＋キャプティブポータル判定
                await Dispatcher.InvokeAsync(() =>
                {
                    if (DataContext is MainViewModel v) UpdateTray(v);
                    if (result.Success && result.BehindCaptivePortal)
                        new Views.CaptivePortalDialog(ssid, adapterId) { Owner = this }.ShowDialog();
                });
            },
            async (adapterId) =>
            {
                // DisconnectCommand は UI スレッドで実行
                var ad = Dispatcher.Invoke(() => vm.Adapters.FirstOrDefault(a => a.Id == adapterId));
                if (ad is null) return;
                await ad.DisconnectCommand.ExecuteAsync(null);
                _ = Dispatcher.InvokeAsync(() => { if (DataContext is MainViewModel v) UpdateTray(v); });
            });

        if (vm.SelectedAdapter is { } sel)
            _tray.UpdateStatus(sel.ConnectedSsid, sel.CurrentSignal);
    }

    // ── JumpList更新 ──────────────────────────────────
    private void UpdateJumpList(MainViewModel vm)
    {
        _jumpList?.Update(
            vm.SelectedAdapter?.SourceNetworks ?? Array.Empty<WifiNetwork>(),
            _history?.GetRecentSsids(5) ?? Array.Empty<string>());
    }
}
