using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WorkTime.Desktop.Services;

namespace WorkTime.Desktop;

/// <summary>
/// The main desktop window renders the deployed WebReact interface. The
/// previous SQLite client remains available for sending its saved queue.
/// </summary>
internal sealed class SharedWebWindow : Window
{
    private readonly TextBox _server = new() { MinWidth = 240 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _content = new();
    private readonly Button _connect = new() { Content = "Подключиться" };
    private readonly string _settings = Path.Combine(DesktopPaths.DataDirectory, "web-server.txt");
    private SharedWebHost? _host;
    private NativeWebView? _webView;
    private bool _saving;
    private bool _closed;

    public SharedWebWindow()
    {
        Title = "WorkTime";
        Width = 1200;
        Height = 900;
        MinWidth = 650;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _server.Text = File.Exists(_settings) ? File.ReadAllText(_settings) : "http://localhost:8080";
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 8) };
        controls.Children.Add(new TextBlock { Text = "Сервер", VerticalAlignment = VerticalAlignment.Center });
        controls.Children.Add(_server);
        _connect.Click += async (_, _) => await ConnectAsync();
        controls.Children.Add(_connect);
        var refresh = new Button { Content = "Обновить" };
        refresh.Click += async (_, _) => { if (_connect.IsEnabled) await ConnectAsync(); };
        controls.Children.Add(refresh);
        var previous = new Button { Content = "Локальная очередь" };
        previous.Click += async (_, _) => await new MainWindow().ShowDialog(this);
        controls.Children.Add(previous);

        var root = new DockPanel();
        DockPanel.SetDock(controls, Dock.Top);
        root.Children.Add(controls);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(_content);
        Content = root;

        Opened += async (_, _) => await ConnectAsync();
        Closed += async (_, _) =>
        {
            _closed = true;
            _content.Child = null;
            if (_host is not null) await _host.DisposeAsync();
        };
    }

    private async Task ConnectAsync()
    {
        _connect.IsEnabled = false;
        _status.Text = "Загрузка WorkTime…";
        _status.Foreground = Brushes.Gray;
        try
        {
            var address = SharedWebHost.Normalize(_server.Text ?? "");
            _content.Child = null;
            _webView = null;
            if (_host is not null)
            {
                await _host.DisposeAsync();
                _host = null;
            }
            _host = await SharedWebHost.StartAsync(address.AbsoluteUri);
            if (_closed)
            {
                await _host.DisposeAsync();
                return;
            }

            var origin = _host.Origin;
            var view = new NativeWebView();
            view.EnvironmentRequested += (_, args) =>
            {
                if (args is WindowsWebView2EnvironmentRequestedEventArgs windows)
                    windows.UserDataFolder = Path.Combine(DesktopPaths.DataDirectory, "webview-profile");
                if (args is LinuxWpeWebViewEnvironmentRequestedEventArgs linux)
                {
                    linux.DataDirectory = Path.Combine(DesktopPaths.DataDirectory, "webview-data");
                    linux.CacheDirectory = Path.Combine(DesktopPaths.DataDirectory, "webview-cache");
                }
                if (args is GtkWebViewEnvironmentRequestedEventArgs gtk)
                {
                    gtk.BaseDataDirectory = Path.Combine(DesktopPaths.DataDirectory, "webview-gtk-data");
                    gtk.BaseCacheDirectory = Path.Combine(DesktopPaths.DataDirectory, "webview-gtk-cache");
                }
            };
            view.NavigationStarted += (_, args) =>
            {
                if (args.Request is Uri url && url.Scheme != "about" &&
                    url.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
                    args.Cancel = true;
            };
            view.NavigationCompleted += (_, args) =>
            {
                _status.Text = args.IsSuccess ? "" : "Не удалось загрузить WorkTime. Проверьте сервер.";
            };
            view.WebMessageReceived += async (_, args) => await SaveReportAsync(args.Body);
            _webView = view;
            _content.Child = view;
            view.Source = origin;
            await File.WriteAllTextAsync(_settings, address.AbsoluteUri);
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Foreground = Brushes.Firebrick;
        }
        finally { _connect.IsEnabled = true; }
    }

    private async Task SaveReportAsync(string? message)
    {
        if (_saving || string.IsNullOrEmpty(message)) return;
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() != "save-report") return;
            var name = Path.GetFileName(root.GetProperty("name").GetString());
            var bytes = Convert.FromBase64String(root.GetProperty("data").GetString() ?? "");
            if (string.IsNullOrWhiteSpace(name)) return;
            _saving = true;
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Сохранить отчёт",
                    SuggestedFileName = name
                });
                if (file is null) return;
                await using var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(bytes);
                _status.Text = "Отчёт сохранён.";
            });
        }
        catch (Exception ex) { _status.Text = "Не удалось сохранить отчёт: " + ex.Message; }
        finally { _saving = false; }
    }
}
