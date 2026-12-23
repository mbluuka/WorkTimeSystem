using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WorkTime.Client.Data;
using WorkTime.Client.Models;
using WorkTime.Client.Services;
using WorkTime.Client.Storage;
using WorkTime.Desktop.Services;

namespace WorkTime.Desktop;

/// <summary>
/// Десктоп-клиент (FR20): те же сценарии, что веб и консоль — крупные кнопки
/// «Начать день / Перерыв / Вернуться / Закончить», локальная SQLite-БД и
/// индикатор очереди синхронизации. Работает офлайн, синхронизируется в фоне.
/// UI собран кодом (без XAML), поэтому проект одинаково собирается на
/// Windows и Linux, включая RED OS.
/// </summary>
public class MainWindow : Window
{
    private const string DefaultServerUrl = "http://localhost:8080";

    // Внимательно с статическими полями здесь: InvariantGlobalization=true
    // запрещает new CultureInfo("ru-RU") — это уронило бы весь класс типа
    // TypeInitializationException при первом обращении к любому статическому члену.
    private static readonly Dictionary<WorkEventType, string> TypeLabels = new()
    {
        { WorkEventType.StartWork, "Начало работы" },
        { WorkEventType.StartBreak, "Перерыв" },
        { WorkEventType.EndBreak, "Возврат с перерыва" },
        { WorkEventType.EndWork, "Конец работы" }
    };

    private readonly LocalDbContext _db = new(DesktopPaths.DatabasePath);
    private readonly LocalEventStore _store;
    private readonly DesktopApiClient _api;
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _autoSyncTimer;

    /// <summary>
    /// Признак выполняющейся синхронизации. Нужен, потому что сигналов
    /// несколько (действие, кнопка, таймер, событие сети) и они могут
    /// прийти одновременно — второй параллельный проход только дублировал бы
    /// запросы к серверу.
    /// </summary>
    private bool _syncing;
    private bool _actionInProgress;
    private bool _restoringSelection;
    private bool _online;
    private List<LocalWorkEvent>? _serverEvents;

    private Guid _userId;
    private Guid _deviceId;
    private string _role = "Employee";
    private List<ProjectInfo> _projects = new();

    /// <summary>
    /// Все доступные пользователю задачи (назначенные, общий пул проектов,
    /// проекты, где он ответственный). Хранятся целиком, чтобы история могла
    /// показать название задачи даже для другого проекта.
    /// </summary>
    private List<TaskInfo> _allTasks = new();

    /// <summary>Задачи выбранного проекта — то, что видит выпадающий список.</summary>
    private List<TaskInfo> _projectTasks = new();

    private TextBox _serverBox = null!;
    private TextBox _emailBox = null!;
    private TextBox _passwordBox = null!;
    private Button _loginButton = null!;
    private TextBlock _loginStatus = null!;

    private Panel _loginPanel = null!;
    private Panel _workPanel = null!;

    private TextBlock _statusText = null!;
    private TextBlock _timerText = null!;
    private TextBlock _userText = null!;
    private TextBlock _syncText = null!;
    private Button _startButton = null!;
    private Button _breakButton = null!;
    private Button _resumeButton = null!;
    private Button _endButton = null!;
    private Button _syncButton = null!;
    private ComboBox _projectBox = null!;
    private ComboBox _taskBox = null!;
    private TextBlock _taskHint = null!;
    private Button _subtasksButton = null!;
    private ListBox _eventsList = null!;

    public MainWindow()
    {
        _store = new LocalEventStore(_db);
        _api = new DesktopApiClient(DefaultServerUrl);

        Title = "WorkTime — учёт рабочего времени";
        Width = 860;
        Height = 820;
        MinWidth = 600;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(BuildLoginPanel());
        root.Children.Add(BuildWorkPanel());

        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        _ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += (_, _) => RefreshClock();

        // FR10: попытка дослать очередь раз в 20 секунд. Таймер нужен потому,
        // что «сеть есть» не значит «сервер доступен»: после перезапуска
        // контейнера или подключения к другой сети событие сети может не
        // прийти, а записи должны уйти сами.
        _autoSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _autoSyncTimer.Tick += async (_, _) => await TrySyncAsync(auto: true);

        Opened += OnWindowOpened;
        Closed += (_, _) =>
        {
            _ticker.Stop();
            _autoSyncTimer.Stop();
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            _db.Dispose();
        };
    }

    // ============================================================
    // Конструкция интерфейса
    // ============================================================

    private Panel BuildLoginPanel()
    {
        _loginPanel = new StackPanel { Spacing = 10, Margin = new Thickness(24) };

        _loginPanel.Children.Add(new TextBlock
        {
            Text = "WorkTime",
            FontSize = 30,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        _loginPanel.Children.Add(new TextBlock
        {
            Text = "Десктоп-клиент · Windows / RED OS",
            Foreground = Brushes.Gray,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        _loginPanel.Children.Add(Label("Сервер"));
        _serverBox = new TextBox { Text = DefaultServerUrl };
        _loginPanel.Children.Add(_serverBox);

        _loginPanel.Children.Add(Label("Email"));
        _emailBox = new TextBox { Watermark = "employee@worktime.local" };
        _loginPanel.Children.Add(_emailBox);

        _loginPanel.Children.Add(Label("Пароль"));
        // PasswordBox в Avalonia 11 нет в базовом пакете — маскируем TextBox
        _passwordBox = new TextBox { Watermark = "••••••••", PasswordChar = '•' };
        _loginPanel.Children.Add(_passwordBox);

        _loginButton = new Button
        {
            Content = "Войти",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 8),
            FontSize = 15
        };
        _loginButton.Click += OnLoginClick;
        _loginPanel.Children.Add(_loginButton);

        _loginStatus = new TextBlock
        {
            Text = "Демо: employee@worktime.local / Employee@123",
            Foreground = Brushes.Gray,
            TextWrapping = TextWrapping.Wrap
        };
        _loginPanel.Children.Add(_loginStatus);

        return _loginPanel;
    }

    private Panel BuildWorkPanel()
    {
        _workPanel = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(20),
            IsVisible = false
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _userText = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        var logout = new Button { Content = "Выйти" };
        logout.Click += OnLogoutClick;
        Grid.SetColumn(_userText, 0);
        Grid.SetColumn(logout, 1);
        header.Children.Add(_userText);
        header.Children.Add(logout);
        _workPanel.Children.Add(header);
        var workspace = new Button { Content = "История, отчёты, проекты и управление", HorizontalAlignment = HorizontalAlignment.Stretch };
        workspace.Click += async (_, _) =>
        {
            await new WorkspaceWindow(_api, _userId, _role).ShowDialog(this);
            try
            {
                var projects = await _api.GetProjectsAsync();
                var selectedProject = SelectedProjectId();
                _projects = projects;
                _restoringSelection = true;
                try
                {
                    RebuildProjectBox();
                    if (selectedProject is Guid id)
                        _projectBox.SelectedItem = _projectBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag is Guid tag && tag == id);
                }
                finally { _restoringSelection = false; }
            }
            catch (Exception ex)
            {
                _syncText.Text = "Не удалось обновить проекты: " + ex.Message;
            }
            await TrySyncAsync(auto: false);
        };
        _workPanel.Children.Add(workspace);

        _statusText = new TextBlock
        {
            FontSize = 22,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _workPanel.Children.Add(_statusText);

        _timerText = new TextBlock
        {
            FontSize = 34,
            FontFamily = new FontFamily("Consolas,monospace"),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _workPanel.Children.Add(_timerText);

        _workPanel.Children.Add(Label("Проект"));
        _projectBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _projectBox.SelectionChanged += OnProjectSelectionChanged;
        _workPanel.Children.Add(_projectBox);

        _workPanel.Children.Add(Label("Задача"));
        _taskBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _taskBox.SelectionChanged += (_, _) => { if (!_restoringSelection) _ = RefreshAsync(); };
        _workPanel.Children.Add(_taskBox);

        _taskHint = new TextBlock
        {
            Text = "Выберите проект и задачу — время учитывается по задаче",
            Foreground = Brushes.Gray,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        };
        _workPanel.Children.Add(_taskHint);

        var buttons = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("*,*")
        };

        _startButton = ActionButton("▶ Начать задачу", Brushes.SeaGreen);
        _startButton.Click += (_, _) => OnAction(WorkEventType.StartWork);

        _breakButton = ActionButton("⏸ Пауза", Brushes.DarkOrange);
        _breakButton.Click += (_, _) => OnAction(WorkEventType.StartBreak);

        _resumeButton = ActionButton("▶ Продолжить", Brushes.SteelBlue);
        _resumeButton.Click += (_, _) => OnAction(WorkEventType.EndBreak);

        _endButton = ActionButton("■ Завершить задачу", Brushes.Firebrick);
        _endButton.Click += (_, _) => OnAction(WorkEventType.EndWork);

        Grid.SetRow(_startButton, 0); Grid.SetColumn(_startButton, 0);
        Grid.SetRow(_breakButton, 0); Grid.SetColumn(_breakButton, 1);
        Grid.SetRow(_resumeButton, 1); Grid.SetColumn(_resumeButton, 0);
        Grid.SetRow(_endButton, 1); Grid.SetColumn(_endButton, 1);

        foreach (var b in new[] { _startButton, _breakButton, _resumeButton, _endButton })
        {
            b.Margin = new Thickness(4);
            buttons.Children.Add(b);
        }

        _workPanel.Children.Add(buttons);

        _subtasksButton = new Button
        {
            Content = "Подзадачи и проделанная работа…",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8),
            IsEnabled = false
        };
        _subtasksButton.Click += OnSubtasksClick;
        _workPanel.Children.Add(_subtasksButton);

        var syncRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _syncText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _syncButton = new Button { Content = "Синхронизировать" };
        _syncButton.Click += OnSyncClick;
        Grid.SetColumn(_syncText, 0);
        Grid.SetColumn(_syncButton, 1);
        syncRow.Children.Add(_syncText);
        syncRow.Children.Add(_syncButton);
        _workPanel.Children.Add(syncRow);

        _workPanel.Children.Add(new Separator());
        _workPanel.Children.Add(Label("История событий"));
        _eventsList = new ListBox { MaxHeight = 260 };
        _workPanel.Children.Add(_eventsList);

        return _workPanel;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.DimGray
    };

    private static Button ActionButton(string text, IBrush background) => new()
    {
        Content = text,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(10, 14),
        FontSize = 15,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        Background = background
    };

    // ============================================================
    // Жизненный цикл
    // ============================================================

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            await _store.InitializeAsync();
        }
        catch (Exception ex)
        {
            _loginStatus.Text = "Не удалось открыть локальную базу: " + ex.Message;
        }

        // FR10: восстановление связи — отдельный сигнал, помимо таймера.
        // NetworkChange срабатывает сразу, как только в системе появился
        // рабочий сетевой интерфейс, поэтому очередь уходит без ожидания
        // очередного тика.
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    private async void OnNetworkAvailabilityChanged(
        object? sender,
        NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable)
        {
            return;
        }

        // Событие приходит из сетевого потока — переключаемся на UI-поток,
        // потому что TrySyncAsync трогает элементы интерфейса.
        await Dispatcher.UIThread.InvokeAsync(() => TrySyncAsync(auto: true));
    }

    private async void OnLoginClick(object? sender, RoutedEventArgs e)
    {
        var url = _serverBox.Text?.Trim();
        var email = _emailBox.Text?.Trim();
        var password = _passwordBox.Text;

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            _loginStatus.Text = "Введите email и пароль.";
            return;
        }

        _loginButton.IsEnabled = false;
        _loginStatus.Text = "Вход...";
        _loginStatus.Foreground = Brushes.Gray;

        try
        {
            if (!string.Equals(url, _api.BaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                _api.Rebase(url ?? DefaultServerUrl);
            }

            var auth = await _api.LoginAsync(email, password);

            if (auth is null)
            {
                _loginStatus.Text = "Неверные учётные данные или сервер недоступен.";
                _loginStatus.Foreground = Brushes.Firebrick;
                return;
            }

            _userId = DesktopApiClient.DecodeUserId(auth.Token);
            _role = auth.Role;

            if (_userId == Guid.Empty || _actionInProgress)
            {
                _loginStatus.Text = "Сервер вернул токен без идентификатора пользователя.";
                _loginStatus.Foreground = Brushes.Firebrick;
                return;
            }

            var existingEvents = await _store.GetAllAsync();
            var previousDevice = existingEvents.LastOrDefault(item => item.UserId == _userId)?.DeviceId;
            var seed = $"{DesktopPaths.GetOrCreateDeviceId()}:{_api.BaseUrl}:{_userId}";
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
            _deviceId = previousDevice ?? new Guid(hash.AsSpan(0, 16));

            // Устройство нужно серверу для FK-проверки событий; при офлайне
            // регистрация отложится до первой успешной синхронизации.
            await _api.RegisterDeviceAsync(
                _deviceId,
                _userId,
                $"{Environment.MachineName} (Desktop)",
                OperatingSystem.IsWindows() ? "Windows" : "Linux");

            await EnterWorkspaceAsync(email);
        }
        catch (Exception ex)
        {
            _loginStatus.Text = "Ошибка сети: " + ex.Message;
            _loginStatus.Foreground = Brushes.Firebrick;
        }
        finally
        {
            _loginButton.IsEnabled = true;
        }
    }

    private async Task EnterWorkspaceAsync(string email)
    {
        _loginPanel.IsVisible = false;
        _workPanel.IsVisible = true;
        _userText.Text = $"{email} · {_role}";

        _serverEvents = null;
        _online = false;
        _projects = await _api.GetProjectsAsync();
        RebuildProjectBox();

        await LoadTasksAsync();
        await TrySyncAsync(auto: true);
        await RefreshAsync();
        _ticker.Start();

        // FR10: периодическая попытка выгрузки очереди при наличии сессии.
        _autoSyncTimer.Start();
    }

    private void OnLogoutClick(object? sender, RoutedEventArgs e)
    {
        if (_syncing || _actionInProgress)
        {
            _syncText.Text = "Дождитесь завершения синхронизации.";
            return;
        }
        _ticker.Stop();
        _autoSyncTimer.Stop();
        _api.SetToken(null);
        _userId = Guid.Empty;
        _serverEvents = null;
        _workPanel.IsVisible = false;
        _loginPanel.IsVisible = true;
        _allTasks = new List<TaskInfo>();
        _projectTasks = new List<TaskInfo>();
        _loginStatus.Text = "Вы вышли. Локальные записи сохранены и синхронизируются при следующем входе.";
        _loginStatus.Foreground = Brushes.Gray;
    }

    // ============================================================
    // Проекты и задачи
    // ============================================================

    private void RebuildProjectBox()
    {
        _projectBox.Items.Clear();
        _projectBox.Items.Add(new ComboBoxItem { Content = "Выберите проект", Tag = (Guid?)null });

        foreach (var p in _projects)
        {
            var role = p.MyRole == "Manager"
                ? " (ответственный)"
                : p.MyRole == "Responsible"
                    ? " (ответственный)"
                    : string.Empty;
            _projectBox.Items.Add(new ComboBoxItem { Content = p.Name + role, Tag = (Guid?)p.Id });
        }

        _projectBox.SelectedIndex = _projects.Count > 0 ? 1 : 0;
    }

    private Guid? SelectedProjectId()
    {
        // Tag хранит (Guid?) — проверяем через object-паттерн, чтобы не
        // требовать не-nullable Guid в шаблоне.
        if (_projectBox.SelectedItem is ComboBoxItem item &&
            item.Tag is Guid id)
        {
            return id;
        }

        return null;
    }

    /// <summary>
    /// Загружает задачи, доступные пользователю. Без фильтра — чтобы история
    /// могла подписать событие задачи из любого проекта.
    /// </summary>
    private async Task LoadTasksAsync()
    {
        var tasks = await _api.Tasks.GetMyTasksAsync();

        if (tasks is null)
        {
            // Нет связи: оставляем то, что уже известно, и не прячем
            // названия задач в истории.
            return;
        }

        _allTasks = tasks;
        ApplyTaskFilter();
    }

    private void ApplyTaskFilter()
    {
        var projectId = SelectedProjectId();

        _projectTasks = _allTasks
            .Where(t => projectId is null || t.ProjectId == projectId)
            .ToList();

        RebuildTaskBox();
    }

    private void RebuildTaskBox()
    {
        var previous = SelectedTaskId();

        _taskBox.Items.Clear();
        _taskBox.Items.Add(new ComboBoxItem { Content = "Выберите задачу", Tag = (Guid?)null });

        foreach (var t in _projectTasks)
        {
            var label = $"{t.Title}";
            if (!t.CanTrack)
            {
                label += " — только просмотр";
            }
            else if (t.Status is "Done" or "Cancelled")
            {
                label += $" — {StatusLabel(t.Status)}";
            }

            _taskBox.Items.Add(new ComboBoxItem { Content = label, Tag = (Guid?)t.Id });
        }

        // Сохраняем выбор, если задача осталась в списке, иначе — первый пункт.
        var index = 0;
        if (previous is { } id)
        {
            for (var i = 0; i < _taskBox.Items.Count; i++)
            {
                if (_taskBox.Items[i] is ComboBoxItem item && item.Tag is Guid tag && tag == id)
                {
                    index = i;
                    break;
                }
            }
        }

        _taskBox.SelectedIndex = index;
    }

    private Guid? SelectedTaskId()
    {
        if (_taskBox.SelectedItem is ComboBoxItem item && item.Tag is Guid id)
        {
            return id;
        }

        return null;
    }

    /// <summary>Задача, по которой можно учитывать время.</summary>
    private TaskInfo? SelectedTrackableTask()
    {
        if (SelectedTaskId() is not { } id)
        {
            return null;
        }

        var task = _allTasks.Find(t => t.Id == id);
        return task is { CanTrack: true } ? task : null;
    }

    private void OnProjectSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ApplyTaskFilter();
        if (!_restoringSelection) _ = RefreshAsync();
    }

    private async void OnSubtasksClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedTaskId() is not { } taskId)
        {
            return;
        }

        var window = new SubtasksWindow(_api, taskId);
        await window.ShowDialog(this);

        // Списки подзадач и наработки по задаче изменились.
        await LoadTasksAsync();
        await RefreshAsync();
    }

    // ============================================================
    // Данные и статус
    // ============================================================

    private async Task RefreshAsync()
    {
        if (_userId == Guid.Empty || _restoringSelection) return;
        var local = (await _store.GetAllAsync()).Where(e => e.UserId == _userId).ToList();
        var events = _serverEvents is null ? local : _serverEvents.Concat(local.Where(e => e.SyncStatus == SyncStatus.Pending))
            .DistinctBy(e => e.Id).OrderBy(e => e.Timestamp).ToList();
        var pending = local.Count(x => x.SyncStatus == SyncStatus.Pending);

        _eventsList.ItemsSource = events
            .OrderByDescending(x => x.Timestamp)
            .Take(50)
            .Select(x => $"{x.Timestamp.ToLocalTime():dd.MM.yyyy HH:mm}  " +
                        $"{Label(x.Type)}  " +
                        $"{ProjectName(x.ProjectId)}  " +
                        $"{TaskTitle(x.TaskId)}  " +
                        (x.SyncStatus == SyncStatus.Pending ? "○ офлайн" : "✓ сервер"))
            .ToList();

        var key = StatusKey(events);
        if (key is "working" or "break")
        {
            var active = events.LastOrDefault(e => e.TaskId.HasValue);
            _restoringSelection = true;
            try
            {
                if (active?.ProjectId is Guid projectId && SelectedProjectId() != projectId)
                    _projectBox.SelectedItem = _projectBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is Guid id && id == projectId);
                if (active?.TaskId is Guid taskId && SelectedTaskId() != taskId)
                    _taskBox.SelectedItem = _taskBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is Guid id && id == taskId);
            }
            finally { _restoringSelection = false; }
        }
        var task = SelectedTrackableTask();

        // Учёт времени привязан к задаче: без выбранной доступной задачи
        // кнопки работы выключены (FR: пользователь выбирает проект → задачу).
        _startButton.IsEnabled = !_actionInProgress && key is "idle" or "done" && task is not null && task.Status is not ("Done" or "Cancelled");
        _breakButton.IsEnabled = !_actionInProgress && key == "working" && task is not null;
        _resumeButton.IsEnabled = !_actionInProgress && key == "break" && task is not null;
        _endButton.IsEnabled = !_actionInProgress && key is "working" or "break" && task is not null;
        _projectBox.IsEnabled = key is "idle" or "done";
        _taskBox.IsEnabled = key is "idle" or "done";
        _subtasksButton.IsEnabled = SelectedTaskId() is not null;

        _taskHint.Text = task is null
            ? (_allTasks.Count == 0
                ? "Нет доступных задач — попросите ответственного назначить задачу вам"
                : "Выберите задачу, по которой хотите учитывать время")
            : $"{task.Title} · срок до {task.DueDate.ToLocalTime():dd.MM.yyyy} · " +
              $"по таймеру {Minutes(task.TrackedMinutes)}, по подзадачам {Minutes(task.SubtaskMinutes)}";

        _taskHint.Foreground = task is null ? Brushes.DarkOrange : Brushes.Gray;

        _syncText.Text = pending > 0
            ? $"{pending} записей ждут синхронизации"
            : _online ? "Всё синхронизировано" : "Нет связи с сервером";
        _syncText.Foreground = pending > 0 || !_online ? Brushes.DarkOrange : Brushes.SeaGreen;

        (_statusText.Text, _statusText.Foreground, _timerText.IsVisible) = key switch
        {
            "working" => ("Работаю", Brushes.SeaGreen, true),
            "break" => ("Перерыв", Brushes.DarkOrange, false),
            "done" => ("Задача завершена", Brushes.SteelBlue, false),
            _ => ("Выберите задачу", Brushes.Gray, false)
        };

        if (key == "working")
        {
            _currentStart = LastOpenStart(events)?.Timestamp;
        }
        else
        {
            _currentStart = null;
            _timerText.Text = string.Empty;
        }
    }

    private DateTime? _currentStart;

    private void RefreshClock()
    {
        if (_currentStart is not { } start)
        {
            return;
        }

        var elapsed = DateTime.UtcNow - start;
        _timerText.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private static string Label(WorkEventType type) =>
        TypeLabels.TryGetValue(type, out var label) ? label : type.ToString();

    private string ProjectName(Guid? projectId)
    {
        if (projectId is not { } id)
        {
            return "—";
        }

        return _projects.Find(p => p.Id == id)?.Name ?? "—";
    }

    private string TaskTitle(Guid? taskId)
    {
        if (taskId is not { } id)
        {
            return "—";
        }

        return _allTasks.Find(t => t.Id == id)?.Title ?? "—";
    }

    private static string Minutes(long minutes) =>
        minutes >= 60 ? $"{minutes / 60} ч {minutes % 60} мин" : $"{minutes} мин";

    /// <summary>Статус задачи на языке интерфейса.</summary>
    private static string StatusLabel(string status) => status switch
    {
        "InProgress" => "в работе",
        "Paused" => "на паузе",
        "Done" => "завершена",
        "Cancelled" => "отменена",
        _ => "новая"
    };

    /// <summary>
    /// Статус задачи, соответствующий событию таймера: старт и возврат с
    /// паузы — работа, пауза — пауза, завершение — готово.
    /// </summary>
    private static string StatusForEvent(WorkEventType type) => type switch
    {
        WorkEventType.StartWork => "InProgress",
        WorkEventType.EndBreak => "InProgress",
        WorkEventType.StartBreak => "Paused",
        WorkEventType.EndWork => "Done",
        _ => "InProgress"
    };

    /// <summary>
    /// Ключ статуса по последнему событию. Совпадает с логикой веб-клиента,
    /// чтобы на всех платформах сотрудник видел одно и то же состояние.
    /// </summary>
    private static string StatusKey(List<LocalWorkEvent> events)
    {
        var todays = events
            .OrderBy(x => x.Timestamp)
            .ToList();

        if (todays.Count == 0)
        {
            return "idle";
        }

        return todays[^1].Type switch
        {
            WorkEventType.StartWork => "working",
            WorkEventType.EndBreak => "working",
            WorkEventType.StartBreak => "break",
            WorkEventType.EndWork => "done",
            _ => "idle"
        };
    }

    /// <summary>Старт, после которого не было окончания дня — точка отсчёта таймера.</summary>
    private static LocalWorkEvent? LastOpenStart(List<LocalWorkEvent> events)
    {
        var todays = events
            .OrderByDescending(x => x.Timestamp)
            .ToList();

        foreach (var ev in todays)
        {
            if (ev.Type is WorkEventType.StartWork or WorkEventType.EndBreak)
            {
                return ev;
            }

            if (ev.Type is WorkEventType.EndWork or WorkEventType.StartBreak)
            {
                return null;
            }
        }

        return null;
    }

    // ============================================================
    // Действия сотрудника (FR1–FR5, FR9)
    // ============================================================

    private async void OnAction(WorkEventType type)
    {
        if (_userId == Guid.Empty || _actionInProgress)
        {
            return;
        }

        var task = SelectedTrackableTask();

        if (task is null)
        {
            _syncText.Text = "Сначала выберите доступную задачу — время учитывается по задаче.";
            _syncText.Foreground = Brushes.DarkOrange;
            return;
        }

        SetBusy(true);

        try
        {
            var now = DateTime.UtcNow;

            await _store.AddAsync(new LocalWorkEvent
            {
                Id = Guid.NewGuid(),
                UserId = _userId,
                DeviceId = _deviceId,
                Type = type,
                Timestamp = now,
                CreatedAt = now,
                SyncStatus = SyncStatus.Pending,
                DeviceSeq = await _store.NextDeviceSeqAsync(),
                // Проект подставляется сервером по задаче, но локально он нужен
                // и для отображения истории без обращения к сети.
                ProjectId = task.ProjectId,
                TaskId = task.Id
            });

            // Статус задачи на сервере обновляем сразу: панель руководителя
            // должна видеть «в работе / на паузе / завершена», а не только
            // после синхронизации очереди. При отсутствии сети не критично.
            if (!string.IsNullOrEmpty(_api.Token))
            {
                await _api.Tasks.UpdateTaskStatusAsync(task.Id, StatusForEvent(type));
            }

            // Запись уже видна пользователю локально; отправка на сервер — в фоне.
            await RefreshAsync();
            await TrySyncAsync(auto: true);
            await LoadTasksAsync();
        }
        catch (Exception ex)
        {
            _syncText.Text = "Ошибка сохранения: " + ex.Message;
            _syncText.Foreground = Brushes.Firebrick;
        }
        finally
        {
            SetBusy(false);
            await RefreshAsync();
        }
    }

    private async void OnSyncClick(object? sender, RoutedEventArgs e)
    {
        SetBusy(true);

        try
        {
            await TrySyncAsync(auto: false);
        }
        finally
        {
            SetBusy(false);
            await RefreshAsync();
        }
    }

    private async Task TrySyncAsync(bool auto)
    {
        if (_userId == Guid.Empty || string.IsNullOrEmpty(_api.Token))
        {
            return;
        }

        // Сигналы (действие, кнопка, таймер, появление сети) могут совпасть
        // по времени — второй параллельный проход не нужен.
        if (_syncing)
        {
            return;
        }

        _syncing = true;

        try
        {
            // SyncService пишет прогресс в Console — вне терминала это безопасно.
            await _api.SyncPendingEventsAsync(_store, _userId);
            _serverEvents = await _api.GetEventsAsync(_userId);
            _online = true;
            await RefreshAsync();

            // После успешной отправки пересчитываем наработку по задачам.
            await LoadTasksAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _online = false;
            // Офлайн — штатное состояние: данные остаются в локальной очереди.
            _syncText.Text = auto
                ? "Нет связи с сервером — записи сохранены локально."
                : "Нет связи с сервером — записи сохранены локально. " + ex.Message;
            _syncText.Foreground = Brushes.DarkOrange;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SetBusy(bool busy)
    {
        _actionInProgress = busy;
        if (busy)
        {
            _startButton.IsEnabled = false;
            _breakButton.IsEnabled = false;
            _resumeButton.IsEnabled = false;
            _endButton.IsEnabled = false;
        }
        _syncButton.IsEnabled = !busy;
    }
}
