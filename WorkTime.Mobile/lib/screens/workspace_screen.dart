// ignore_for_file: deprecated_member_use
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../models/work_event.dart';
import '../services/api_client.dart';

typedef RecordData = Map<String, dynamic>;

String _value(RecordData row, String key) => row[key]?.toString() ?? '';
String _name(RecordData row) => _value(row, 'fullName').isNotEmpty
    ? _value(row, 'fullName')
    : _value(row, 'email');
List<RecordData> _rows(dynamic value) =>
    (value as List? ?? []).cast<RecordData>();
String _date(dynamic value) {
  final date = DateTime.tryParse(value?.toString() ?? '')?.toLocal();
  if (date == null) return '';
  String pad(int value) => value.toString().padLeft(2, '0');
  return '${pad(date.day)}.${pad(date.month)}.${date.year} ${pad(date.hour)}:${pad(date.minute)}';
}

String _label(String value) =>
    const {
      'Employee': 'Сотрудник',
      'Manager': 'Руководитель',
      'Admin': 'Администратор',
      'Director': 'Директор',
      'Member': 'Участник',
      'Responsible': 'Ответственный',
      'New': 'Новая',
      'InProgress': 'В работе',
      'Paused': 'На паузе',
      'Done': 'Завершена',
      'Cancelled': 'Отменена',
    }[value] ??
    value;

class WorkspaceScreen extends StatelessWidget {
  final ApiClient api;
  final String userId;
  final String role;
  const WorkspaceScreen({
    super.key,
    required this.api,
    required this.userId,
    required this.role,
  });

  bool get admin => role == 'Admin' || role == 'Director';
  bool get manager => admin || role == 'Manager';

  @override
  Widget build(BuildContext context) {
    final pages = <(IconData, String, Widget)>[
      (
        Icons.bar_chart,
        'Мои отчёты',
        _ReportsScreen(api: api, userId: userId, admin: admin),
      ),
      (
        Icons.history,
        'История событий',
        _EventsScreen(api: api, userId: userId, manager: manager, admin: admin),
      ),
      (
        Icons.folder_outlined,
        'Проекты и задачи',
        _ProjectsScreen(api: api, manager: manager, admin: admin),
      ),
      if (manager)
        (
          Icons.analytics_outlined,
          'Отчёты команды',
          _ReportsScreen(api: api, userId: userId, admin: admin, team: true),
        ),
      if (manager)
        (
          Icons.people_outline,
          'Сотрудники',
          _UsersScreen(api: api, userId: userId, admin: admin),
        ),
      if (admin)
        (Icons.fact_check_outlined, 'Журнал аудита', _AuditScreen(api: api)),
    ];
    return Scaffold(
      appBar: AppBar(title: const Text('Рабочее пространство')),
      body: ListView(
        padding: const EdgeInsets.all(12),
        children: [
          Padding(
            padding: const EdgeInsets.all(12),
            child: Text(
              _label(role),
              style: Theme.of(context).textTheme.titleLarge,
            ),
          ),
          for (final (icon, title, page) in pages)
            Card(
              child: ListTile(
                leading: Icon(icon),
                title: Text(title),
                trailing: const Icon(Icons.chevron_right),
                onTap: () => Navigator.push(
                  context,
                  MaterialPageRoute<void>(builder: (_) => page),
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class _Field {
  final String key, label, value;
  final List<String>? choices;
  final bool password;
  const _Field(
    this.key,
    this.label, [
    this.value = '',
    this.choices,
    this.password = false,
  ]);
}

Future<RecordData?> _form(
  BuildContext context,
  String title,
  List<_Field> fields,
) async {
  final values = <String, dynamic>{
    for (final field in fields) field.key: field.value,
  };
  return showDialog<RecordData>(
    context: context,
    builder: (dialog) => AlertDialog(
      title: Text(title),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            for (final field in fields)
              Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: field.choices == null
                    ? TextFormField(
                        initialValue: field.value,
                        obscureText: field.password,
                        decoration: InputDecoration(
                          labelText: field.label,
                          border: const OutlineInputBorder(),
                        ),
                        onChanged: (value) => values[field.key] = value,
                      )
                    : DropdownButtonFormField<String>(
                        initialValue: field.value,
                        isExpanded: true,
                        decoration: InputDecoration(labelText: field.label),
                        items: field.choices!
                            .map(
                              (value) => DropdownMenuItem(
                                value: value,
                                child: Text(_label(value)),
                              ),
                            )
                            .toList(),
                        onChanged: (value) => values[field.key] = value,
                      ),
              ),
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(dialog),
          child: const Text('Отмена'),
        ),
        FilledButton(
          onPressed: () => Navigator.pop(dialog, values),
          child: const Text('Сохранить'),
        ),
      ],
    ),
  );
}

Future<bool> _confirm(BuildContext context, String message) async =>
    await showDialog<bool>(
      context: context,
      builder: (dialog) => AlertDialog(
        title: const Text('Подтверждение'),
        content: Text(message),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(dialog, false),
            child: const Text('Отмена'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(dialog, true),
            child: const Text('Удалить'),
          ),
        ],
      ),
    ) ??
    false;

Future<RecordData?> _choose(
  BuildContext context,
  String title,
  List<RecordData> options,
  String Function(RecordData) display,
) => showDialog<RecordData>(
  context: context,
  builder: (dialog) => SimpleDialog(
    title: Text(title),
    children: [
      for (final option in options)
        SimpleDialogOption(
          onPressed: () => Navigator.pop(dialog, option),
          child: Text(display(option)),
        ),
      if (options.isEmpty)
        const Padding(
          padding: EdgeInsets.all(16),
          child: Text('Нет доступных записей'),
        ),
    ],
  ),
);

class _ResourceScreen extends StatefulWidget {
  final String title;
  final Future<List<RecordData>> Function() load;
  final Widget Function(
    BuildContext,
    RecordData,
    Future<void> Function(Future<void> Function()),
  )
  tile;
  final Widget Function(
    BuildContext,
    Future<void> Function(Future<void> Function()),
  )?
  header;
  const _ResourceScreen({
    super.key,
    required this.title,
    required this.load,
    required this.tile,
    this.header,
  });
  @override
  State<_ResourceScreen> createState() => _ResourceScreenState();
}

class _ResourceScreenState extends State<_ResourceScreen> {
  List<RecordData> _items = [];
  String? _error;
  bool _busy = true;
  @override
  void initState() {
    super.initState();
    _reload();
  }

  Future<void> _reload() async {
    if (mounted) {
      setState(() {
        _busy = true;
        _error = null;
      });
    }
    try {
      final items = await widget.load();
      if (mounted) setState(() => _items = items);
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _run(Future<void> Function() action) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await action();
      await _reload();
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(
      title: Text(widget.title),
      actions: [
        IconButton(
          tooltip: 'Обновить',
          onPressed: _busy ? null : _reload,
          icon: const Icon(Icons.refresh),
        ),
      ],
    ),
    body: RefreshIndicator(
      onRefresh: _reload,
      child: ListView(
        padding: const EdgeInsets.all(12),
        children: [
          if (_busy) const LinearProgressIndicator(),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.all(10),
              child: Text(
                _error!,
                style: TextStyle(color: Theme.of(context).colorScheme.error),
              ),
            ),
          if (widget.header != null) widget.header!(context, _run),
          if (!_busy && _items.isEmpty && _error == null)
            const ListTile(title: Text('Нет записей')),
          for (final item in _items) widget.tile(context, item, _run),
        ],
      ),
    ),
  );
}

Widget _actionMenu(Map<String, VoidCallback> actions) =>
    PopupMenuButton<String>(
      onSelected: (key) => actions[key]?.call(),
      itemBuilder: (_) => actions.keys
          .map((key) => PopupMenuItem(value: key, child: Text(key)))
          .toList(),
    );

class _UsersScreen extends StatelessWidget {
  final ApiClient api;
  final String userId;
  final bool admin;
  const _UsersScreen({
    required this.api,
    required this.userId,
    required this.admin,
  });
  Future<void> _edit(BuildContext context, RecordData? user) async {
    final values = await _form(
      context,
      user == null ? 'Новый сотрудник' : 'Редактировать сотрудника',
      [
        if (user == null) const _Field('email', 'Email'),
        _Field('fullName', 'ФИО', user?['fullName'] ?? ''),
        if (user == null) const _Field('password', 'Пароль', '', null, true),
        _Field('role', 'Роль', user?['role'] ?? 'Employee', [
          'Employee',
          'Manager',
          'Admin',
          'Director',
        ]),
      ],
    );
    if (values == null) return;
    await api.request(
      user == null ? 'POST' : 'PUT',
      user == null ? '/api/users' : '/api/users/${user['id']}',
      body: values,
    );
  }

  @override
  Widget build(BuildContext context) => _ResourceScreen(
    title: 'Сотрудники',
    load: () => api.rows('/api/users'),
    header: admin
        ? (ctx, run) => FilledButton.icon(
            icon: const Icon(Icons.person_add),
            label: const Text('Добавить сотрудника'),
            onPressed: () => run(() => _edit(ctx, null)),
          )
        : null,
    tile: (ctx, row, run) => Card(
      child: ListTile(
        title: Text(_name(row)),
        subtitle: Text(
          '${row['email']} · ${_label(_value(row, 'role'))}${row['isBlocked'] == true ? ' · Заблокирован' : ''}',
        ),
        trailing: admin
            ? _actionMenu({
                'Редактировать': () => run(() => _edit(ctx, row)),
                if (row['id'] != userId)
                  row['isBlocked'] == true
                      ? 'Разблокировать'
                      : 'Заблокировать': () => run(() async {
                    await api.request(
                      'POST',
                      '/api/users/${row['id']}/${row['isBlocked'] == true ? 'unblock' : 'block'}',
                    );
                  }),
                if (row['id'] != userId)
                  'Удалить': () => run(() async {
                    if (await _confirm(ctx, 'Удалить ${row['email']}?')) {
                      await api.request('DELETE', '/api/users/${row['id']}');
                    }
                  }),
              })
            : null,
      ),
    ),
  );
}

class _ProjectsScreen extends StatelessWidget {
  final ApiClient api;
  final bool manager, admin;
  const _ProjectsScreen({
    required this.api,
    required this.manager,
    required this.admin,
  });
  Future<void> _edit(BuildContext context, RecordData? project) async {
    final values = await _form(context, 'Проект', [
      _Field('name', 'Название', project?['name'] ?? ''),
      _Field('description', 'Описание', project?['description'] ?? ''),
    ]);
    if (values != null) {
      await api.request(
        project == null ? 'POST' : 'PUT',
        project == null ? '/api/projects' : '/api/projects/${project['id']}',
        body: values,
      );
    }
  }

  @override
  Widget build(BuildContext context) => _ResourceScreen(
    title: 'Проекты',
    load: () => api.rows('/api/projects'),
    header: manager
        ? (ctx, run) => FilledButton.icon(
            icon: const Icon(Icons.add),
            label: const Text('Создать проект'),
            onPressed: () => run(() => _edit(ctx, null)),
          )
        : null,
    tile: (ctx, row, run) => Card(
      child: Column(
        children: [
          ListTile(
            title: Text(_value(row, 'name')),
            subtitle: Text(
              '${_label(_value(row, 'myRole'))} · Задач: ${row['taskCount']}\n${_value(row, 'description')}',
            ),
            trailing: admin
                ? _actionMenu({
                    'Редактировать': () => run(() => _edit(ctx, row)),
                    'Удалить': () => run(() async {
                      if (await _confirm(
                        ctx,
                        'Удалить проект ${row['name']}?',
                      )) {
                        await api.request(
                          'DELETE',
                          '/api/projects/${row['id']}',
                        );
                      }
                    }),
                  })
                : null,
          ),
          OverflowBar(
            alignment: MainAxisAlignment.start,
            children: [
              TextButton.icon(
                icon: const Icon(Icons.task_alt),
                label: const Text('Задачи'),
                onPressed: () => Navigator.push(
                  ctx,
                  MaterialPageRoute<void>(
                    builder: (_) =>
                        _TasksScreen(api: api, project: row, admin: admin),
                  ),
                ),
              ),
              TextButton.icon(
                icon: const Icon(Icons.people),
                label: const Text('Участники'),
                onPressed: () => Navigator.push(
                  ctx,
                  MaterialPageRoute<void>(
                    builder: (_) =>
                        _MembersScreen(api: api, project: row, admin: admin),
                  ),
                ),
              ),
            ],
          ),
        ],
      ),
    ),
  );
}

class _MembersScreen extends StatelessWidget {
  final ApiClient api;
  final RecordData project;
  final bool admin;
  const _MembersScreen({
    required this.api,
    required this.project,
    required this.admin,
  });
  String get path => '/api/projects/${project['id']}/members';
  bool get manage =>
      admin ||
      project['myRole'] == 'Manager' ||
      project['myRole'] == 'Responsible';
  @override
  Widget build(BuildContext context) => _ResourceScreen(
    title: 'Участники проекта',
    load: () => api.rows(path),
    header: manage
        ? (ctx, run) => FilledButton.icon(
            icon: const Icon(Icons.person_add),
            label: const Text('Добавить участника'),
            onPressed: () => run(() async {
              final users = await api.rows('/api/users');
              final members = await api.rows(path);
              if (!ctx.mounted) return;
              final member = await _choose(
                ctx,
                'Сотрудник',
                users
                    .where((u) => !members.any((m) => m['userId'] == u['id']))
                    .toList(),
                _name,
              );
              if (member == null || !ctx.mounted) return;
              final values = await _form(ctx, 'Роль в проекте', [
                const _Field('projectRole', 'Роль', 'Member', [
                  'Member',
                  'Responsible',
                ]),
              ]);
              if (values != null) {
                await api.request(
                  'POST',
                  path,
                  body: {...values, 'userId': member['id']},
                );
              }
            }),
          )
        : null,
    tile: (ctx, row, run) => Card(
      child: ListTile(
        title: Text(_name(row)),
        subtitle: Text(_label(_value(row, 'projectRole'))),
        trailing: (row['canEditRole'] == true || row['canEditMembers'] == true)
            ? _actionMenu({
                if (row['canEditRole'] == true)
                  'Изменить роль': () => run(() async {
                    final values = await _form(ctx, 'Роль участника', [
                      _Field('projectRole', 'Роль', row['projectRole'], [
                        'Member',
                        'Responsible',
                      ]),
                    ]);
                    if (values != null) {
                      await api.request(
                        'PUT',
                        '$path/${row['userId']}',
                        body: {...values, 'userId': row['userId']},
                      );
                    }
                  }),
                if (row['canEditMembers'] == true)
                  'Удалить': () => run(() async {
                    if (await _confirm(
                      ctx,
                      'Исключить ${_name(row)} из проекта?',
                    )) {
                      await api.request('DELETE', '$path/${row['userId']}');
                    }
                  }),
              })
            : null,
      ),
    ),
  );
}

class _TasksScreen extends StatelessWidget {
  final ApiClient api;
  final RecordData project;
  final bool admin;
  const _TasksScreen({
    required this.api,
    required this.project,
    required this.admin,
  });
  Future<void> _edit(BuildContext context, RecordData? task) async {
    final members = await api.rows('/api/projects/${project['id']}/members');
    if (!context.mounted) return;
    final values = await _form(context, 'Задача', [
      _Field('title', 'Название', task?['title'] ?? ''),
      _Field('description', 'Описание', task?['description'] ?? ''),
      if (task == null)
        const _Field('durationDays', 'Срок (суток)', '7')
      else
        _Field('status', 'Статус', task['status'], [
          'New',
          'InProgress',
          'Paused',
          'Done',
          'Cancelled',
        ]),
    ]);
    if (values == null || !context.mounted) return;
    if (task == null) {
      final days = int.tryParse(values['durationDays']);
      if (days == null || days < 1) {
        throw const FormatException('Введите положительный срок в сутках');
      }
      values['durationDays'] = days;
      values['projectId'] = project['id'];
    }
    final selected = <String>{
      for (final m in _rows(task?['members'])) m['userId'] as String,
    };
    String? responsible = task?['assigneeId'] as String?;
    final accepted = await showDialog<bool>(
      context: context,
      builder: (dialog) => StatefulBuilder(
        builder: (context, update) => AlertDialog(
          title: const Text('Ответственный и участники'),
          content: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                DropdownButtonFormField<String>(
                  initialValue: members.any((m) => m['userId'] == responsible)
                      ? responsible
                      : '',
                  isExpanded: true,
                  decoration: const InputDecoration(labelText: 'Ответственный'),
                  items: [
                    const DropdownMenuItem(
                      value: '',
                      child: Text('Не назначен'),
                    ),
                    for (final m in members)
                      DropdownMenuItem(
                        value: m['userId'] as String,
                        child: Text(_name(m), overflow: TextOverflow.ellipsis),
                      ),
                  ],
                  onChanged: (value) =>
                      update(() => responsible = value == '' ? null : value),
                ),
                for (final member in members)
                  CheckboxListTile(
                    title: Text(_name(member)),
                    value:
                        selected.contains(member['userId']) ||
                        responsible == member['userId'],
                    onChanged: responsible == member['userId']
                        ? null
                        : (checked) => update(() {
                            if (checked == true) {
                              selected.add(member['userId']);
                            } else {
                              selected.remove(member['userId']);
                            }
                          }),
                  ),
              ],
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialog, false),
              child: const Text('Отмена'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(dialog, true),
              child: const Text('Сохранить'),
            ),
          ],
        ),
      ),
    );
    if (accepted != true) return;
    if (responsible != null) selected.add(responsible!);
    values['assigneeId'] = responsible;
    values['memberIds'] = selected.toList();
    if (task != null) values['clearAssignee'] = responsible == null;
    await api.request(
      task == null ? 'POST' : 'PUT',
      task == null ? '/api/tasks' : '/api/tasks/${task['id']}',
      body: values,
    );
  }

  @override
  Widget build(BuildContext context) => _ResourceScreen(
    title: 'Задачи · ${project['name']}',
    load: () => api.rows('/api/tasks/project/${project['id']}'),
    header: (admin || project['canManageTasks'] == true)
        ? (ctx, run) => FilledButton.icon(
            icon: const Icon(Icons.add),
            label: const Text('Создать задачу'),
            onPressed: () => run(() => _edit(ctx, null)),
          )
        : null,
    tile: (ctx, row, run) => Card(
      child: ListTile(
        title: Text(_value(row, 'title')),
        subtitle: Text(
          '${_label(_value(row, 'status'))} · ${row['assigneeName'] ?? 'Без ответственного'}\nСрок: ${_date(row['dueDate'])}\nТаймер: ${row['trackedMinutes']} мин · Подзадачи: ${row['subtaskMinutes']} мин',
        ),
        onTap: () => Navigator.push(
          ctx,
          MaterialPageRoute<void>(
            builder: (_) => _SubtaskScreen(api: api, task: row),
          ),
        ),
        trailing: row['canManage'] == true
            ? _actionMenu({
                'Редактировать / участники': () => run(() => _edit(ctx, row)),
                'Удалить': () => run(() async {
                  if (await _confirm(ctx, 'Удалить задачу ${row['title']}?')) {
                    await api.request('DELETE', '/api/tasks/${row['id']}');
                  }
                }),
              })
            : null,
      ),
    ),
  );
}

class _SubtaskScreen extends StatelessWidget {
  final ApiClient api;
  final RecordData task;
  const _SubtaskScreen({required this.api, required this.task});
  String get path => '/api/tasks/${task['id']}/subtasks';
  Future<void> _edit(BuildContext context, RecordData? task) async {
    final values = await _form(context, 'Проделанная работа', [
      _Field('title', 'Что сделано', task?['title'] ?? ''),
      _Field('description', 'Описание', task?['description'] ?? ''),
      _Field(
        'minutesSpent',
        'Минуты',
        task?['minutesSpent']?.toString() ?? '30',
      ),
    ]);
    if (values == null) return;
    final minutes = int.tryParse(values['minutesSpent']);
    if (minutes == null || minutes < 0) {
      throw const FormatException('Укажите целое число минут');
    }
    await api.request(
      task == null ? 'POST' : 'PUT',
      task == null ? path : '$path/${task['id']}',
      body: {...values, 'minutesSpent': minutes, 'isCompleted': true},
    );
  }

  @override
  Widget build(BuildContext context) => _ResourceScreen(
    title: 'Подзадачи',
    load: () => api.rows(path),
    header: task['canTrack'] == true || task['canManage'] == true
        ? (ctx, run) => FilledButton(
            onPressed: () => run(() => _edit(ctx, null)),
            child: const Text('Добавить подзадачу'),
          )
        : null,
    tile: (ctx, row, run) => Card(
      child: ListTile(
        title: Text(_value(row, 'title')),
        subtitle: Text(
          '${row['description'] ?? ''} · ${row['minutesSpent']} мин',
        ),
        trailing: task['canTrack'] == true || task['canManage'] == true
            ? _actionMenu({
                'Редактировать': () => run(() => _edit(ctx, row)),
                'Удалить': () => run(() async {
                  if (await _confirm(ctx, 'Удалить подзадачу?')) {
                    await api.request('DELETE', '$path/${row['id']}');
                  }
                }),
              })
            : null,
      ),
    ),
  );
}

class _EventsScreen extends StatefulWidget {
  final ApiClient api;
  final String userId;
  final bool manager, admin;
  const _EventsScreen({
    required this.api,
    required this.userId,
    required this.manager,
    required this.admin,
  });
  @override
  State<_EventsScreen> createState() => _EventsScreenState();
}

class _EventsScreenState extends State<_EventsScreen> {
  String? userFilter;
  @override
  Widget build(BuildContext context) {
    final api = widget.api;
    return _ResourceScreen(
      key: ValueKey(userFilter),
      title: 'История событий',
      load: () async => (await api.rows(
        '/api/workevents${widget.manager && userFilter == null ? '' : '?userId=${userFilter ?? widget.userId}'}',
      )).reversed.toList(),
      header: widget.manager
          ? (ctx, run) => OutlinedButton(
              onPressed: () => run(() async {
                final users = await api.rows('/api/users');
                if (!ctx.mounted) return;
                final selected = await _choose(ctx, 'Сотрудник', [
                  {'id': null, 'email': 'Все сотрудники'},
                  ...users,
                ], _name);
                if (selected != null && mounted) {
                  setState(() => userFilter = selected['id'] as String?);
                }
              }),
              child: const Text('Фильтр по сотруднику'),
            )
          : null,
      tile: (ctx, row, run) {
        final type = WorkEventType.fromWireName(row['type'] as String?);
        final timestamp = DateTime.parse(row['timestamp'] as String);
        final edit =
            widget.manager &&
            (widget.admin ||
                timestamp.isAfter(
                  DateTime.now().subtract(const Duration(days: 7)),
                ));
        return Card(
          child: ListTile(
            title: Text(type.label),
            subtitle: Text(
              '${_date(row['timestamp'])}\n${row['userName'] ?? ''} · ${row['taskTitle'] ?? ''}',
            ),
            trailing: edit
                ? _actionMenu({
                    'Редактировать': () => run(() async {
                      final date = await showDatePicker(
                        context: ctx,
                        initialDate: timestamp.toLocal(),
                        firstDate: DateTime(2020),
                        lastDate: DateTime.now().add(const Duration(days: 1)),
                      );
                      if (date == null || !ctx.mounted) return;
                      final time = await showTimePicker(
                        context: ctx,
                        initialTime: TimeOfDay.fromDateTime(
                          timestamp.toLocal(),
                        ),
                      );
                      if (time == null || !ctx.mounted) return;
                      final values = await _form(ctx, 'Тип события', [
                        _Field(
                          'type',
                          'Тип',
                          type.wireName,
                          WorkEventType.values.map((e) => e.wireName).toList(),
                        ),
                      ]);
                      if (values == null) return;
                      await api.request(
                        'PUT',
                        '/api/workevents/${row['id']}',
                        body: {
                          ...values,
                          'timestamp': DateTime(
                            date.year,
                            date.month,
                            date.day,
                            time.hour,
                            time.minute,
                          ).toUtc().toIso8601String(),
                          'projectId': row['projectId'],
                          'taskId': row['taskId'],
                        },
                      );
                    }),
                    'Удалить': () => run(() async {
                      if (await _confirm(ctx, 'Удалить событие?')) {
                        await api.request(
                          'DELETE',
                          '/api/workevents/${row['id']}',
                        );
                      }
                    }),
                  })
                : null,
          ),
        );
      },
    );
  }
}

class _AuditScreen extends StatefulWidget {
  final ApiClient api;
  const _AuditScreen({required this.api});
  @override
  State<_AuditScreen> createState() => _AuditScreenState();
}

class _AuditScreenState extends State<_AuditScreen> {
  int page = 1, totalPages = 1;
  @override
  Widget build(BuildContext context) => _ResourceScreen(
    key: ValueKey(page),
    title: 'Журнал аудита',
    load: () async {
      final response = await widget.api.request(
        'GET',
        '/api/auditlogs?page=$page&pageSize=50',
      ) as RecordData;
      totalPages = response['totalPages'] as int? ?? 1;
      return _rows(response['items']);
    },
    header: (_, run) => Row(
      mainAxisAlignment: MainAxisAlignment.spaceBetween,
      children: [
        IconButton(
          onPressed: page > 1 ? () => setState(() => page--) : null,
          icon: const Icon(Icons.chevron_left),
        ),
        Text('Страница $page'),
        IconButton(
          onPressed: () {
            if (page < totalPages) setState(() => page++);
          },
          icon: const Icon(Icons.chevron_right),
        ),
      ],
    ),
    tile: (_, row, run) => Card(
      child: ListTile(
        title: Text(_value(row, 'action')),
        subtitle: Text(
          '${_date(row['timestamp'])}\n${row['targetUserName'] ?? ''}\n${row['details'] ?? ''}',
        ),
      ),
    ),
  );
}

class _ReportsScreen extends StatefulWidget {
  final ApiClient api;
  final String userId;
  final bool admin, team;
  const _ReportsScreen({
    required this.api,
    required this.userId,
    required this.admin,
    this.team = false,
  });
  @override
  State<_ReportsScreen> createState() => _ReportsScreenState();
}

class _ReportsScreenState extends State<_ReportsScreen> {
  late DateTimeRange range = DateTimeRange(
    start: DateTime.now().subtract(const Duration(days: 7)),
    end: DateTime.now(),
  );
  String mode = 'team';
  bool busy = false;
  String? error;
  List<RecordData> items = [];
  RecordData report = {};
  static const _files = MethodChannel('worktime/files');

  DateTime get from =>
      DateTime(range.start.year, range.start.month, range.start.day).toUtc();
  DateTime get to => DateTime(
    range.end.year,
    range.end.month,
    range.end.day + 1,
  ).subtract(const Duration(microseconds: 1)).toUtc();
  String get query => Uri(
    queryParameters: {
      'from': from.toIso8601String(),
      'to': to.toIso8601String(),
    },
  ).query;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _run(Future<void> Function() action) async {
    if (busy) return;
    setState(() {
      busy = true;
      error = null;
    });
    try {
      await action();
    } catch (e) {
      if (mounted) setState(() => error = e.toString());
    } finally {
      if (mounted) setState(() => busy = false);
    }
  }

  Future<void> _load() => _run(() async {
    final path = widget.team ? mode : 'summary';
    final response = await widget.api.request(
      'GET',
      '/api/reports/$path?$query&userId=${widget.userId}',
    ) as RecordData;
    final key = switch (path) {
      'team' => 'employees',
      'team/by-project' => 'projects',
      'tasks' => 'tasks',
      _ => 'days',
    };
    if (mounted) {
      setState(() {
        report = response;
        items = _rows(response[key]);
      });
    }
  });
  Future<void> _export(String extension) => _run(() async {
    String userId = widget.userId;
    Object? body;
    if (widget.team && extension == 'pdf') {
      final users = await widget.api.rows('/api/users');
      final projects = await widget.api.rows('/api/projects');
      if (!mounted) return;
      final selectedUsers = <String>{};
      final selectedProjects = <String>{};
      final accepted = await showDialog<bool>(
        context: context,
        builder: (dialog) => StatefulBuilder(
          builder: (context, update) => AlertDialog(
            title: const Text('Сводный PDF'),
            content: SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  const Text('Сотрудники (пусто — все)'),
                  for (final u in users)
                    CheckboxListTile(
                      title: Text(_name(u)),
                      value: selectedUsers.contains(u['id']),
                      onChanged: (v) => update(() {
                        if (v == true) {
                          selectedUsers.add(u['id']);
                        } else {
                          selectedUsers.remove(u['id']);
                        }
                      }),
                    ),
                  const Text('Проекты (пусто — все)'),
                  for (final p in projects)
                    CheckboxListTile(
                      title: Text(_value(p, 'name')),
                      value: selectedProjects.contains(p['id']),
                      onChanged: (v) => update(() {
                        if (v == true) {
                          selectedProjects.add(p['id']);
                        } else {
                          selectedProjects.remove(p['id']);
                        }
                      }),
                    ),
                ],
              ),
            ),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(dialog, false),
                child: const Text('Отмена'),
              ),
              FilledButton(
                onPressed: () => Navigator.pop(dialog, true),
                child: const Text('Экспорт'),
              ),
            ],
          ),
        ),
      );
      if (accepted != true) return;
      body = {
        'from': from.toIso8601String(),
        'to': to.toIso8601String(),
        'userIds': selectedUsers.toList(),
        'projectIds': selectedProjects.toList(),
      };
    } else if (widget.team) {
      final users = await widget.api.rows('/api/users');
      if (!mounted) return;
      final user = await _choose(
        context,
        'Сотрудник для экспорта',
        users,
        _name,
      );
      if (user == null) return;
      userId = user['id'] as String;
    }
    final bytes = await widget.api.download(
      '/api/reports/export/$extension${body == null ? '?$query&userId=$userId' : ''}',
      body: body,
    );
    final saved = await _files.invokeMethod<bool>('save', {
      'name': 'worktime_report.$extension',
      'bytes': bytes,
      'mime': extension == 'pdf'
          ? 'application/pdf'
          : 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    if (saved == true && mounted) {
      ScaffoldMessenger.of(context)
          .showSnackBar(const SnackBar(content: Text('Отчёт сохранён')));
    }
  });
  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: Text(widget.team ? 'Отчёты команды' : 'Мои отчёты')),
    body: ListView(
      padding: const EdgeInsets.all(16),
      children: [
        OutlinedButton.icon(
          icon: const Icon(Icons.date_range),
          label: Text(
            '${_date(range.start).split(' ').first} — ${_date(range.end).split(' ').first}',
          ),
          onPressed: busy
              ? null
              : () async {
                  final picked = await showDateRangePicker(
                    context: context,
                    firstDate: DateTime(2020),
                    lastDate: DateTime.now(),
                    initialDateRange: range,
                  );
                  if (picked != null && mounted) {
                    setState(() => range = picked);
                    await _load();
                  }
                },
        ),
        if (widget.team)
          DropdownButtonFormField<String>(
            initialValue: mode,
            decoration: const InputDecoration(labelText: 'Вид отчёта'),
            items: const [
              DropdownMenuItem(value: 'team', child: Text('По сотрудникам')),
              DropdownMenuItem(
                value: 'team/by-project',
                child: Text('По проектам'),
              ),
              DropdownMenuItem(value: 'tasks', child: Text('По задачам')),
            ],
            onChanged: busy
                ? null
                : (value) {
                    if (value != null) {
                      setState(() => mode = value);
                      _load();
                    }
                  },
          ),
        const SizedBox(height: 8),
        FilledButton(
          onPressed: busy ? null : _load,
          child: const Text('Сформировать'),
        ),
        Wrap(
          spacing: 8,
          children: [
            OutlinedButton.icon(
              icon: const Icon(Icons.download),
              label: const Text('XLSX'),
              onPressed: busy ? null : () => _export('xlsx'),
            ),
            if (widget.admin)
              OutlinedButton.icon(
                icon: const Icon(Icons.picture_as_pdf),
                label: const Text('PDF'),
                onPressed: busy ? null : () => _export('pdf'),
              ),
          ],
        ),
        if (busy) const LinearProgressIndicator(),
        if (error != null)
          Text(
            error!,
            style: TextStyle(color: Theme.of(context).colorScheme.error),
          ),
        if (report.isNotEmpty)
          Card(
            child: ListTile(
              title: const Text('Всего за период'),
              subtitle: Text(
                '${report['totalWorkMinutes'] ?? report['totalTeamMinutes'] ?? report['totalTrackedMinutes'] ?? 0} мин работы · ${report['totalBreakMinutes'] ?? report['totalSubtaskMinutes'] ?? 0} мин перерывов / подзадач',
              ),
            ),
          ),
        for (final item in items)
          Card(
            child: ListTile(
              title: Text(
                (item['userName'] ??
                        item['projectName'] ??
                        item['title'] ??
                        _date(item['date']))
                    .toString(),
              ),
              subtitle: Text(
                [
                  if (item['title'] != null) item['title'],
                  'Работа: ${item['totalWorkMinutes'] ?? item['workMinutes'] ?? item['trackedMinutes'] ?? 0} мин',
                  if (item['totalBreakMinutes'] != null ||
                      item['breakMinutes'] != null)
                    'Перерыв: ${item['totalBreakMinutes'] ?? item['breakMinutes']} мин',
                  if (item['subtaskMinutes'] != null)
                    'Подзадачи: ${item['subtaskMinutes']} мин',
                ].join(' · '),
              ),
            ),
          ),
        if (!busy && items.isEmpty && error == null)
          const ListTile(title: Text('За период записей нет')),
      ],
    ),
  );
}
