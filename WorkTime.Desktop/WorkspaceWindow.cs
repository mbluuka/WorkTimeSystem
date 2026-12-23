using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WorkTime.Desktop.Services;

namespace WorkTime.Desktop;

internal sealed class WorkspaceWindow : Window
{
    private readonly DesktopApiClient _api;
    private readonly Guid _userId;
    private readonly string _role;
    private readonly StackPanel _body = new() { Spacing = 12, Margin = new Thickness(24) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _list = new() { Height = 260 };
    private Func<Task>? _refresh;
    private bool _busy;
    private bool Admin => _role is "Admin" or "Director";
    private bool Manager => Admin || _role == "Manager";

    public WorkspaceWindow(DesktopApiClient api, Guid userId, string role)
    {
        _api = api;
        _userId = userId;
        _role = role;
        Title = "WorkTime — рабочее пространство";
        Width = 960;
        Height = 760;
        MinWidth = 600;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var navigation = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        navigation.Children.Add(Button("Мои отчёты", () => ShowReports(false)));
        navigation.Children.Add(Button("История", ShowEvents));
        navigation.Children.Add(Button("Проекты и задачи", ShowProjects));
        if (Manager)
        {
            navigation.Children.Add(Button("Отчёты команды", () => ShowReports(true)));
            navigation.Children.Add(Button("Сотрудники", ShowUsers));
        }
        if (Admin) navigation.Children.Add(Button("Журнал аудита", () => ShowAudit(1)));
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(navigation, Dock.Top);
        root.Children.Add(navigation);
        DockPanel.SetDock(_message, Dock.Bottom);
        root.Children.Add(_message);
        root.Children.Add(new ScrollViewer { Content = _body });
        Content = root;
        Opened += async (_, _) => await Run(() => ShowReports(false));
    }

    private async Task Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _message.Text = "Загрузка…";
        try { await action(); _message.Text = "Готово"; }
        catch (Exception ex) { _message.Text = ex.Message; }
        finally { _busy = false; }
    }

    private Button Button(string title, Func<Task> action)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 8) };
        button.Click += async (_, _) => await Run(action);
        return button;
    }

    private void Page(string title, Func<Task> refresh)
    {
        _body.Children.Clear();
        _body.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeight.Bold });
        _refresh = refresh;
        _body.Children.Add(Button("Обновить", refresh));
    }

    private void Row(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var control in controls) row.Children.Add(control);
        _body.Children.Add(row);
    }

    private void List(IEnumerable<JsonElement> items, Func<JsonElement, string> title)
    {
        _list.ItemsSource = items.Select(item => new Entry(item, title(item))).ToArray();
        _body.Children.Add(_list);
    }

    private sealed record Entry(JsonElement Data, string Title)
    {
        public override string ToString() => Title;
    }

    private JsonElement Selected() => _list.SelectedItem is Entry entry
        ? entry.Data : throw new InvalidOperationException("Выберите запись в списке.");

    private static string Value(JsonElement data, string key) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value.ToString() : "";

    private static bool Flag(JsonElement data, string key) =>
        bool.TryParse(Value(data, key), out var flag) && flag;

    private static IEnumerable<JsonElement> Items(JsonElement data, string? key = null)
    {
        if (key is not null && (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(key, out data))) return [];
        return data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().ToArray() : [];
    }

    private Task<JsonElement> Get(string path) => _api.RequestAsync("GET", path);
    private async Task Save(string method, string path, object? body = null)
    {
        await _api.RequestAsync(method, path, body);
        if (_refresh is not null) await _refresh();
    }

    private static TextBox Text(string value = "", bool password = false) =>
        new() { Text = value, PasswordChar = password ? '●' : '\0' };

    private static ComboBox Choices(IEnumerable<string> values, string? selected = null)
    {
        var list = values.ToArray();
        return new ComboBox { ItemsSource = list, SelectedIndex = Math.Max(0, Array.IndexOf(list, selected)), HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private static string Choice(ComboBox box) => box.SelectedItem?.ToString() ?? "";

    private async Task<bool> Form(string title, params (string Label, Control Control)[] fields)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(20) };
        var dialog = new Window
        {
            Title = title, Width = 480, Height = 600, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel }
        };
        foreach (var (label, control) in fields)
        {
            panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(control);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var save = new Button { Content = "Сохранить" };
        var cancel = new Button { Content = "Отмена" };
        save.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        return await dialog.ShowDialog<bool>(this);
    }

    private Task<bool> Confirm(string title) => Form("Подтверждение", (title, new TextBlock()));

    private async Task ShowUsers()
    {
        var users = await Get("api/users");
        Page("Сотрудники", ShowUsers);
        List(Items(users), u => $"{Value(u, "fullName")}  •  {Value(u, "email")}  •  {Value(u, "role")}  {(Flag(u, "isBlocked") ? "Заблокирован" : "")}");
        if (!Admin) return;
        Row(Button("Создать", () => EditUser(null)), Button("Редактировать", () => EditUser(Selected())),
            Button("Заблокировать / разблокировать", async () =>
            {
                var u = Selected();
                await Save("POST", $"api/users/{Value(u, "id")}/{(Flag(u, "isBlocked") ? "unblock" : "block")}");
            }),
            Button("Удалить", async () =>
            {
                var u = Selected();
                if (await Confirm($"Удалить {Value(u, "email")}?")) await Save("DELETE", $"api/users/{Value(u, "id")}");
            }));
    }

    private async Task EditUser(JsonElement? user)
    {
        var current = user ?? default;
        var email = Text(Value(current, "email"));
        var name = Text(Value(current, "fullName"));
        var password = Text(password: true);
        var role = Choices(["Employee", "Manager", "Admin", "Director"], Value(current, "role"));
        var fields = new List<(string, Control)> { ("ФИО", name), ("Роль", role) };
        if (user is null) { fields.Insert(0, ("Email", email)); fields.Add(("Пароль", password)); }
        if (await Form(user is null ? "Новый сотрудник" : "Редактирование сотрудника", fields.ToArray()))
        {
            if (user is null) await Save("POST", "api/users", new { email = email.Text, password = password.Text, fullName = name.Text, role = Choice(role) });
            else await Save("PUT", $"api/users/{Value(current, "id")}", new { fullName = name.Text, role = Choice(role) });
        }
    }

    private async Task ShowProjects()
    {
        var projects = await Get("api/projects");
        Page("Проекты", ShowProjects);
        List(Items(projects), p => $"{Value(p, "name")}  •  {Value(p, "myRole")}  •  задач: {Value(p, "taskCount")}  •  {Value(p, "description")}");
        Row(Button("Задачи", () => ShowTasks(Selected())), Button("Участники", () => ShowMembers(Selected())));
        if (Manager) Row(Button("Создать проект", () => EditProject(null)));
        if (Admin) Row(Button("Редактировать", () => EditProject(Selected())), Button("Удалить", async () =>
        {
            var p = Selected();
            if (await Confirm($"Удалить проект {Value(p, "name")}?")) await Save("DELETE", $"api/projects/{Value(p, "id")}");
        }));
    }

    private async Task EditProject(JsonElement? project)
    {
        var p = project ?? default;
        var name = Text(Value(p, "name"));
        var description = Text(Value(p, "description"));
        if (await Form("Проект", ("Название", name), ("Описание", description)))
            await Save(project is null ? "POST" : "PUT", project is null ? "api/projects" : $"api/projects/{Value(p, "id")}", new { name = name.Text, description = description.Text });
    }

    private async Task ShowMembers(JsonElement project)
    {
        var path = $"api/projects/{Value(project, "id")}/members";
        var members = await Get(path);
        Page($"Участники · {Value(project, "name")}", () => ShowMembers(project));
        Row(Button("Назад к проектам", ShowProjects));
        List(Items(members), m => $"{Value(m, "fullName")} • {Value(m, "email")} • {Value(m, "projectRole")}");
        if (!(Manager || Flag(project, "canManageTasks"))) return;
        Row(Button("Добавить", async () =>
        {
            var users = Items(await Get("api/users")).ToArray();
            var user = new ComboBox { ItemsSource = users.Select(u => new Entry(u, Value(u, "email"))).ToArray() };
            var role = Choices(["Member", "Responsible"]);
            if (await Form("Добавить участника", ("Сотрудник", user), ("Роль в проекте", role)) && user.SelectedItem is Entry selected)
                await Save("POST", path, new { userId = Value(selected.Data, "id"), projectRole = Choice(role) });
        }), Button("Изменить роль", async () =>
        {
            var member = Selected();
            var role = Choices(["Member", "Responsible"], Value(member, "projectRole"));
            if (await Form("Роль участника", ("Роль", role)))
                await Save("PUT", $"{path}/{Value(member, "userId")}", new { userId = Value(member, "userId"), projectRole = Choice(role) });
        }), Button("Удалить участника", async () =>
        {
            var member = Selected();
            if (await Confirm($"Удалить {Value(member, "email")} из проекта?")) await Save("DELETE", $"{path}/{Value(member, "userId")}");
        }));
    }

    private async Task ShowTasks(JsonElement project)
    {
        var tasks = await Get($"api/tasks/project/{Value(project, "id")}");
        Page($"Задачи · {Value(project, "name")}", () => ShowTasks(project));
        Row(Button("Назад к проектам", ShowProjects));
        List(Items(tasks), t => $"{Value(t, "title")} • {Value(t, "status")} • {Value(t, "assigneeName")} • {Value(t, "trackedMinutes")} мин");
        Row(Button("Подзадачи", async () =>
        {
            var task = Selected();
            await new SubtasksWindow(_api, Guid.Parse(Value(task, "id"))).ShowDialog(this);
        }));
        if (!Flag(project, "canManageTasks") && !Admin) return;
        Row(Button("Создать задачу", () => EditTask(project, null)), Button("Редактировать / участники", () => EditTask(project, Selected())),
            Button("Удалить", async () =>
            {
                var task = Selected();
                if (await Confirm($"Удалить задачу {Value(task, "title")}?")) await Save("DELETE", $"api/tasks/{Value(task, "id")}");
            }));
    }

    private async Task EditTask(JsonElement project, JsonElement? task)
    {
        var t = task ?? default;
        var projectId = Value(project, "id");
        var title = Text(Value(t, "title"));
        var description = Text(Value(t, "description"));
        var days = new NumericUpDown { Minimum = 1, Maximum = 3650, Value = 7, Increment = 1 };
        var status = Choices(["New", "InProgress", "Paused", "Done", "Cancelled"], Value(t, "status"));
        var members = Items(await Get($"api/projects/{projectId}/members")).ToArray();
        var assignees = new[] { new Entry(default, "Не назначен") }.Concat(members.Select(m => new Entry(m, Value(m, "email")))).ToArray();
        var assignee = new ComboBox { ItemsSource = assignees, SelectedIndex = Math.Max(0, Array.FindIndex(assignees, i => Value(i.Data, "userId") == Value(t, "assigneeId"))) };
        var selectedIds = Items(t, "members").Select(m => Value(m, "userId")).ToHashSet();
        var checks = members.Select(m => (Id: Value(m, "userId"), Check: new CheckBox { Content = Value(m, "email"), IsChecked = selectedIds.Contains(Value(m, "userId")) })).ToArray();
        var checksPanel = new StackPanel();
        foreach (var pair in checks) checksPanel.Children.Add(pair.Check);
        if (!await Form("Задача", ("Название", title), ("Описание", description),
            task is null ? ("Срок (суток)", days) : ("Статус", status), ("Ответственный", assignee), ("Участники", checksPanel))) return;
        var assigned = assignee.SelectedItem is Entry e ? Value(e.Data, "userId") : "";
        var assigneeId = string.IsNullOrEmpty(assigned) ? null : assigned;
        var memberIds = checks.Where(c => c.Check.IsChecked == true).Select(c => c.Id).ToList();
        if (assigneeId is not null && !memberIds.Contains(assigneeId)) memberIds.Add(assigneeId);
        if (task is null) await Save("POST", "api/tasks", new { projectId, title = title.Text, description = description.Text, durationDays = (int)(days.Value ?? 7), assigneeId, memberIds });
        else await Save("PUT", $"api/tasks/{Value(t, "id")}", new { title = title.Text, description = description.Text, status = Choice(status), assigneeId, clearAssignee = assigneeId is null, memberIds });
    }

    private Task ShowEvents() => ShowEventsFor(null);

    private async Task ShowEventsFor(string? selectedUser)
    {
        var path = Manager && selectedUser is null ? "api/workevents" : $"api/workevents?userId={selectedUser ?? _userId.ToString()}";
        var events = await Get(path);
        Page("История событий", () => ShowEventsFor(selectedUser));
        if (Manager)
        {
            var users = new[] { new Entry(default, "Все сотрудники") }
                .Concat(Items(await Get("api/users")).Select(u => new Entry(u, Value(u, "email")))).ToArray();
            var user = new ComboBox { ItemsSource = users, SelectedIndex = Math.Max(0, Array.FindIndex(users, u => Value(u.Data, "id") == selectedUser)) };
            Row(user, Button("Фильтровать", () => ShowEventsFor(user.SelectedItem is Entry u ? NullIfEmpty(Value(u.Data, "id")) : null)));
        }
        List(Items(events).Reverse(), e => $"{Value(e, "timestamp")} • {Value(e, "userName")} • {Value(e, "type")} • {Value(e, "taskTitle")}");
        if (!Manager) return;
        Row(Button("Редактировать", async () =>
        {
            var e = Selected();
            var type = Choices(["StartWork", "StartBreak", "EndBreak", "EndWork"], Value(e, "type"));
            var time = Text(Value(e, "timestamp"));
            if (await Form("Корректировка события", ("Тип", type), ("Время (ISO 8601)", time)) &&
                DateTimeOffset.TryParse(time.Text, out var timestamp))
                await Save("PUT", $"api/workevents/{Value(e, "id")}", new { type = Choice(type), timestamp = timestamp.UtcDateTime, projectId = NullIfEmpty(Value(e, "projectId")), taskId = NullIfEmpty(Value(e, "taskId")) });
        }), Button("Удалить", async () =>
        {
            var e = Selected();
            if (await Confirm($"Удалить событие от {Value(e, "timestamp")}?")) await Save("DELETE", $"api/workevents/{Value(e, "id")}");
        }));
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    private async Task ShowReports(bool team)
    {
        Page(team ? "Отчёты команды" : "Мои отчёты", () => ShowReports(team));
        var from = new DatePicker { SelectedDate = DateTimeOffset.Now.AddDays(-7) };
        var to = new DatePicker { SelectedDate = DateTimeOffset.Now };
        var kind = Choices(team ? ["Команда", "По проектам", "По задачам"] : ["Личный отчёт"]);
        var result = new StackPanel { Spacing = 6 };
        string Range()
        {
            var start = from.SelectedDate?.Date ?? DateTime.Today;
            var end = (to.SelectedDate?.Date ?? DateTime.Today).AddDays(1).AddTicks(-1);
            if (start > end) throw new InvalidOperationException("Проверьте диапазон дат.");
            return $"from={Uri.EscapeDataString(start.ToUniversalTime().ToString("O"))}&to={Uri.EscapeDataString(end.ToUniversalTime().ToString("O"))}";
        }
        async Task Load()
        {
            var path = team ? Choice(kind) switch { "По проектам" => "team/by-project", "По задачам" => "tasks", _ => "team" } : "summary";
            var report = await Get($"api/reports/{path}?{Range()}&userId={_userId}");
            result.Children.Clear();
            var key = path switch { "team" => "employees", "team/by-project" => "projects", "tasks" => "tasks", _ => "days" };
            foreach (var item in Items(report, key))
                result.Children.Add(new TextBlock { Text = path switch
                {
                    "team" => $"{Value(item, "userName")} • работа {Value(item, "totalWorkMinutes")} мин • перерывы {Value(item, "totalBreakMinutes")} мин",
                    "team/by-project" => $"{Value(item, "projectName")} • {Value(item, "totalWorkMinutes")} мин • сотрудников {Value(item, "employeeCount")}",
                    "tasks" => $"{Value(item, "projectName")} / {Value(item, "title")} • таймер {Value(item, "trackedMinutes")} мин • подзадачи {Value(item, "subtaskMinutes")} мин",
                    _ => $"{Value(item, "date")} • работа {Value(item, "workMinutes")} мин • перерывы {Value(item, "breakMinutes")} мин"
                }, TextWrapping = TextWrapping.Wrap });
            if (result.Children.Count == 0) result.Children.Add(new TextBlock { Text = "За период записей нет." });
        }
        Row(from, to, kind, Button("Сформировать", Load));
        if (!team) Row(Button("Экспорт XLSX", () => Export($"api/reports/export/xlsx?{Range()}&userId={_userId}", "report.xlsx")));
        if (team)
        {
            var users = Items(await Get("api/users")).Select(u => new Entry(u, Value(u, "email"))).ToArray();
            var reportUser = new ComboBox { ItemsSource = users, SelectedIndex = users.Length > 0 ? 0 : -1 };
            Row(reportUser, Button("Экспорт XLSX сотрудника", async () =>
            {
                if (reportUser.SelectedItem is not Entry user) throw new InvalidOperationException("Выберите сотрудника.");
                await Export($"api/reports/export/xlsx?{Range()}&userId={Value(user.Data, "id")}", "report.xlsx");
            }));
        }
        if (!team && Admin) Row(Button("Экспорт PDF", () => Export($"api/reports/export/pdf?{Range()}&userId={_userId}", "report.pdf")));
        if (team && Admin) Row(Button("Сводный PDF", async () =>
        {
            var users = Items(await Get("api/users")).Select(u => (Value(u, "id"), new CheckBox { Content = Value(u, "email") })).ToArray();
            var projects = Items(await Get("api/projects")).Select(p => (Value(p, "id"), new CheckBox { Content = Value(p, "name") })).ToArray();
            var userPanel = new StackPanel();
            var projectPanel = new StackPanel();
            foreach (var u in users) userPanel.Children.Add(u.Item2);
            foreach (var p in projects) projectPanel.Children.Add(p.Item2);
            if (await Form("Сводный PDF", ("Сотрудники (пусто — все)", userPanel), ("Проекты (пусто — все)", projectPanel)))
                await Export("api/reports/export/pdf", "team_report.pdf", new
                {
                    from = (from.SelectedDate?.Date ?? DateTime.Today).ToUniversalTime(),
                    to = (to.SelectedDate?.Date ?? DateTime.Today).AddDays(1).AddTicks(-1).ToUniversalTime(),
                    userIds = users.Where(u => u.Item2.IsChecked == true).Select(u => u.Item1).ToArray(),
                    projectIds = projects.Where(p => p.Item2.IsChecked == true).Select(p => p.Item1).ToArray()
                });
        }));
        _body.Children.Add(result);
        await Load();
    }

    private async Task Export(string path, string filename, object? body = null)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = filename, Title = "Сохранить отчёт" });
        if (file is null) return;
        var bytes = await _api.DownloadAsync(path, body);
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await stream.WriteAsync(bytes);
    }

    private async Task ShowAudit(int page)
    {
        var logs = await Get($"api/auditlogs?page={page}&pageSize=50");
        Page("Журнал аудита", () => ShowAudit(page));
        List(Items(logs, "items"), l => $"{Value(l, "timestamp")} • {Value(l, "action")} • {Value(l, "targetUserName")} • {Value(l, "details")}");
        Row(Button("Предыдущая", () => ShowAudit(Math.Max(1, page - 1))),
            new TextBlock { Text = $"Страница {page} из {Value(logs, "totalPages")}" },
            Button("Следующая", () => ShowAudit(Math.Min(page + 1, Math.Max(1, int.Parse(Value(logs, "totalPages")))))));
    }
}
