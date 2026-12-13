using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using WorkTime.Desktop.Services;

namespace WorkTime.Desktop;

/// <summary>
/// Подзадачи задачи: что именно сделано, сколько времени потрачено и текстовое
/// описание результата. Работает напрямую с сервером — подзадачи не входят в
/// локальную очередь синхронизации, поэтому без связи добавление недоступно.
///
/// UI собран кодом (без XAML), чтобы клиент одинаково собирался на Windows
/// и на RED OS.
/// </summary>
public class SubtasksWindow : Window
{
    private readonly DesktopApiClient _api;
    private readonly Guid _taskId;

    private readonly ListBox _list = new() { MaxHeight = 300 };
    private readonly TextBox _titleBox = new() { Watermark = "Что сделано (обязательно)" };
    private readonly TextBox _descriptionBox = new()
    {
        Watermark = "Описание результата работы",
        Height = 80,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBox _minutesBox = new() { Watermark = "Минут", Text = "30" };
    private readonly TextBlock _status = new()
    {
        Foreground = Brushes.Gray,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly Button _addButton = new()
    {
        Content = "Добавить подзадачу",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Padding = new Thickness(10, 8),
        FontWeight = FontWeight.SemiBold
    };

    public SubtasksWindow(DesktopApiClient api, Guid taskId)
    {
        _api = api;
        _taskId = taskId;

        Title = "Подзадачи";
        Width = 480;
        Height = 620;
        MinWidth = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(16) };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _title = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap
        };
        var close = new Button { Content = "Закрыть", Padding = new Thickness(12, 6) };
        close.Click += (_, _) => Close();
        Grid.SetColumn(_title, 0);
        Grid.SetColumn(close, 1);
        header.Children.Add(_title);
        header.Children.Add(close);
        root.Children.Add(header);

        root.Children.Add(new TextBlock
        {
            Text = "Проделанная работа по задаче",
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.DimGray
        });
        root.Children.Add(_list);

        root.Children.Add(new TextBlock
        {
            Text = "Новая подзадача",
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.DimGray
        });
        root.Children.Add(_titleBox);
        root.Children.Add(_descriptionBox);

        var minutesRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        minutesRow.Children.Add(_minutesBox);
        var addButton = _addButton;
        Grid.SetColumn(addButton, 1);
        minutesRow.Children.Add(addButton);
        root.Children.Add(minutesRow);

        root.Children.Add(_status);

        _addButton.Click += OnAddClick;

        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        Opened += async (_, _) => await LoadAsync();
    }

    private readonly TextBlock _title;

    private async Task LoadAsync()
    {
        var tasks = await _api.Tasks.GetMyTasksAsync();
        var task = tasks?.Find(t => t.Id == _taskId);

        _title.Text = task is null
            ? "Подзадачи"
            : $"{task.Title} · срок до {task.DueDate.ToLocalTime():dd.MM.yyyy}";

        var subtasks = await _api.Tasks.GetSubtasksAsync(_taskId) ?? new();

        _list.ItemsSource = subtasks
            .OrderByDescending(s => s.CreatedAt)
            .Select(s =>
            {
                var spent = s.MinutesSpent >= 60
                    ? $"{s.MinutesSpent / 60} ч {s.MinutesSpent % 60} мин"
                    : $"{s.MinutesSpent} мин";
                var state = s.IsCompleted ? "✔" : "○";
                var note = string.IsNullOrWhiteSpace(s.Description)
                    ? string.Empty
                    : $" — {s.Description}";
                return $"{state} {s.Title} · {spent}{note}";
            })
            .ToList();

        _status.Text = subtasks.Count == 0
            ? "Подзадач пока нет. Добавьте первую — так видно, что именно сделано."
            : $"Всего подзадач: {subtasks.Count}, времени: {subtasks.Sum(s => s.MinutesSpent)} мин";
    }

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        var title = _titleBox.Text?.Trim() ?? string.Empty;

        if (title.Length == 0)
        {
            _status.Text = "Укажите, что сделано — заголовок обязателен.";
            _status.Foreground = Brushes.Firebrick;
            return;
        }

        if (!int.TryParse(_minutesBox.Text?.Trim(), out var minutes) || minutes < 0)
        {
            _status.Text = "Время указывается целым числом минут (например, 45).";
            _status.Foreground = Brushes.Firebrick;
            return;
        }

        _addButton.IsEnabled = false;
        _status.Foreground = Brushes.Gray;
        _status.Text = "Сохраняем…";

        var ok = await _api.Tasks.CreateSubtaskAsync(
            _taskId,
            title,
            string.IsNullOrWhiteSpace(_descriptionBox.Text) ? null : _descriptionBox.Text.Trim(),
            minutes);

        _addButton.IsEnabled = true;

        if (!ok)
        {
            _status.Text = "Не удалось сохранить: нет связи с сервером или не хватает прав.";
            _status.Foreground = Brushes.Firebrick;
            return;
        }

        _titleBox.Text = string.Empty;
        _descriptionBox.Text = string.Empty;
        _minutesBox.Text = "30";
        _status.Foreground = Brushes.SeaGreen;
        _status.Text = "Подзадача добавлена.";

        await LoadAsync();
    }
}