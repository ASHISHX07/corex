using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CoreX.Desktop.Services;

namespace CoreX.Desktop.Views;

public partial class MainWindow : Window
{
    private GatewaySettings? _settings;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        LoadConfiguration();
    }

    // ---------- Title bar / window chrome ----------

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnResizeWest(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.West, e);
    private void OnResizeEast(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.East, e);
    private void OnResizeNorth(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.North, e);
    private void OnResizeSouth(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.South, e);
    private void OnResizeNorthWest(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.NorthWest, e);
    private void OnResizeNorthEast(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.NorthEast, e);
    private void OnResizeSouthWest(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.SouthWest, e);
    private void OnResizeSouthEast(object? sender, PointerPressedEventArgs e) => Resize(WindowEdge.SouthEast, e);

    private void Resize(WindowEdge edge, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(edge, e);
    }

    // ---------- Navigation ----------

    private void OnShowOverviewClick(object? sender, RoutedEventArgs e) => ShowTab(config: false);
    private void OnShowConfigClick(object? sender, RoutedEventArgs e) => ShowTab(config: true);

    private void ShowTab(bool config)
    {
        OverviewPanel.IsVisible = !config;
        ConfigPanel.IsVisible = config;

        OverviewNav.Classes.Remove("active");
        ConfigNav.Classes.Remove("active");
        (config ? ConfigNav : OverviewNav).Classes.Add("active");
    }

    // ---------- Configuration ----------

    private void LoadConfiguration()
    {
        try
        {
            _settings = GatewaySettings.Locate();

            // only brokers the gateway currently implements are listed
            BrokerBox.ItemsSource = new List<string> { "Upstox" };
            BrokerBox.SelectedItem = _settings.ActiveBroker == "Upstox" ? "Upstox" : null;

            ApiPollIntervalBox.Text = _settings.ApiPollIntervalMs.ToString(CultureInfo.InvariantCulture);
            CoreXServerPollIntervalBox.Text = _settings.CoreXServerPollIntervalMs.ToString(CultureInfo.InvariantCulture);
            ConfigStatusText.Text = "";
        }
        catch (Exception ex)
        {
            ConfigStatusText.Text = "Could not load config: " + ex.Message;
        }
    }

    private void OnSaveConfigClick(object? sender, RoutedEventArgs e)
    {
        if (_settings is null)
        {
            ConfigStatusText.Text = "Config is not loaded.";
            return;
        }

        if (BrokerBox.SelectedItem is not string broker)
        {
            ConfigStatusText.Text = "Select a broker.";
            return;
        }

        if (!int.TryParse(ApiPollIntervalBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int apiPoll)
            || apiPoll <= 0 || apiPoll > 600_000)
        {
            ConfigStatusText.Text = "Market data poll interval must be between 1 and 600000 ms.";
            return;
        }

        if (!int.TryParse(CoreXServerPollIntervalBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int serverPoll)
            || serverPoll <= 0 || serverPoll > 600_000)
        {
            ConfigStatusText.Text = "Authentication poll interval must be between 1 and 600000 ms.";
            return;
        }

        try
        {
            _settings.Save(broker, apiPoll, serverPoll);
            ConfigStatusText.Text = "Saved. Restart the gateway to apply.";
        }
        catch (Exception ex)
        {
            ConfigStatusText.Text = "Save failed: " + ex.Message;
        }
    }
}