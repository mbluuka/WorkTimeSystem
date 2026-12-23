// В Flutter 3.50 пакет material помечен deprecated в пользу независимого
// material_ui, который мы сознательно не используем (см. pubspec.yaml).
// ignore_for_file: deprecated_member_use
import 'dart:async';

import 'package:flutter/material.dart';

import '../models/work_event.dart';
import '../services/api_client.dart';
import '../services/connectivity_watcher.dart';
import '../services/device_identity.dart';
import '../services/sync_service.dart';
import '../storage/local_event_store.dart';
import 'workspace_screen.dart';

/// Главный экран сотрудника.
///
/// Учёт времени ведётся по задачам проектов: пользователь выбирает доступный
/// проект → задачу, начинает работу, ставит на паузу и завершает. По ходу
/// работы добавляет подзадачи с отметкой времени и описанием того, что сделано.
class HomeScreen extends StatefulWidget {
  final ApiClient api;
  final LocalEventStore store;
  final DeviceIdentity identity;
  final SyncService sync;

  /// Фоновый наблюдатель за сетью (FR10). Экран подписывается на его
  /// события, чтобы история и индикатор очереди обновлялись сами, когда
  /// связь вернулась и очередь ушла на сервер.
  final ConnectivityWatcher watcher;

  final VoidCallback onLogout;

  const HomeScreen({
    super.key,
    required this.api,
    required this.store,
    required this.identity,
    required this.sync,
    required this.watcher,
    required this.onLogout,
  });

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

enum _DayState {
  idle, // задача ещё не начата или уже завершена
  working,
  onBreak;

  String get label => switch (this) {
    _DayState.idle => 'Задача не начата',
    _DayState.working => 'Работаю над задачей',
    _DayState.onBreak => 'Задача на паузе',
  };

  IconData get icon => switch (this) {
    _DayState.idle => Icons.assignment_outlined,
    _DayState.working => Icons.work_outline,
    _DayState.onBreak => Icons.pause_circle_outline,
  };
}

class _HomeScreenState extends State<HomeScreen> {
  _DayState _state = _DayState.idle;
  WorkSummary _summary = const WorkSummary(
    workMinutes: 0,
    breakMinutes: 0,
    days: 0,
    remainingMinutes: 480,
  );
  List<WorkEvent> _events = [];
  List<ProjectInfo> _projects = [];
  List<TaskInfo> _tasks = [];
  String? _selectedProjectId;
  TaskInfo? _selectedTask;
  int _pending = 0;
  String? _activeTaskId;
  String? _activeProjectId;
  DateTime? _timerStart;
  Timer? _ticker;
  bool _online = false;
  bool _busy = false;
  String? _message;
  bool _messageIsError = false;

  /// Employee не может редактировать/удалять записи (FR7).
  bool get _canEdit => widget.identity.role() != 'Employee';
  bool get _active => _state != _DayState.idle;

  @override
  void initState() {
    super.initState();

    // FR10: когда фоновая синхронизация отработала (вернулась сеть или
    // сработал таймер), обновляем историю и индикатор очереди — иначе
    // экран показывал бы устаревшие «ждут отправки».
    widget.watcher.onSynced = (outcome) {
      if (!mounted) return;
      _online = outcome.ok;
      _refresh();
      if (outcome.ok) _loadProjects();
      _show(outcome.summary, isError: !outcome.ok);
    };

    _ticker = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted && _timerStart != null) setState(() {});
    });
    _initialize();
  }

  Future<void> _initialize() async {
    await _refresh();
    if (!mounted) return;
    final cached = widget.identity
        .readCatalog("projects")
        .map(ProjectInfo.fromJson)
        .toList();
    setState(() {
      _projects = cached;
      _selectedProjectId ??= cached.isEmpty ? null : cached.first.id;
    });
    await _loadTasks();
    if (!mounted) return;
    await _loadProjects();
    if (mounted) await _sync();
  }

  @override
  void dispose() {
    _ticker?.cancel();
    // Экран — единственный подписчик; после его закрытия колбэк не нужен
    // и мог бы дёргать setState на уничтоженном State.
    widget.watcher.onSynced = null;
    super.dispose();
  }

  Future<void> _refresh() async {
    final now = DateTime.now();
    final startOfDay = DateTime(now.year, now.month, now.day);
    final endOfDay = startOfDay.add(const Duration(days: 1));

    final userId = widget.identity.userId();
    if (userId == null) return;
    final recent = await widget.store.all(limit: 30, userId: userId);
    final last = recent.isEmpty ? null : recent.first;
    final state = last == null
        ? _DayState.idle
        : switch (last.type) {
            WorkEventType.startWork ||
            WorkEventType.endBreak => _DayState.working,
            WorkEventType.startBreak => _DayState.onBreak,
            WorkEventType.endWork => _DayState.idle,
          };
    final summary = await widget.store.summarize(
      startOfDay.toUtc(),
      endOfDay.toUtc(),
      userId: userId,
    );
    final pending = await widget.store.countPending(userId: userId);
    final changedProject =
        state != _DayState.idle &&
        last?.projectId != null &&
        last!.projectId != _selectedProjectId;

    if (!mounted) return;
    setState(() {
      _state = state;
      _activeTaskId = state == _DayState.idle ? null : last?.taskId;
      _activeProjectId = state == _DayState.idle ? null : last?.projectId;
      _timerStart = state == _DayState.working ? last?.timestamp : null;
      if (changedProject) {
        _selectedProjectId = _activeProjectId;
        _selectedTask = null;
        _tasks = [];
      } else if (_activeTaskId != null) {
        _selectedTask = _firstWhereOrNull(_tasks, (t) => t.id == _activeTaskId);
      }
      _summary = summary;
      _events = recent;
      _pending = pending;
    });
    if (changedProject) await _loadTasks();
  }

  Future<void> _loadProjects() async {
    try {
      final projects = await widget.api.projects();
      if (!mounted) return;
      await widget.identity.saveCatalog(
        "projects",
        projects.map((p) => p.toJson()).toList(),
      );
      if (!mounted) return;

      setState(() {
        _projects = projects;
        if (_activeProjectId != null &&
            projects.any((p) => p.id == _activeProjectId)) {
          _selectedProjectId = _activeProjectId;
        } else if (!projects.any((p) => p.id == _selectedProjectId)) {
          _selectedProjectId = projects.isEmpty ? null : projects.first.id;
          _selectedTask = null;
          _tasks = [];
        }
      });

      await _loadTasks();
    } catch (_) {
      // Офлайн: задачи недоступны, но история и очередь работают.
    }
  }

  /// Задачи выбранного проекта. Офлайн-ошибку глотаем: список остаётся
  /// прежним, чтобы пользователь не терял выбранную задачу.
  Future<void> _loadTasks() async {
    final projectId = _selectedProjectId;
    if (projectId == null) {
      if (mounted) setState(() => _tasks = []);
      return;
    }

    try {
      final cached = widget.identity
          .readCatalog("tasks:$projectId")
          .map(TaskInfo.fromJson)
          .toList();
      if (mounted &&
          projectId == _selectedProjectId &&
          _tasks.isEmpty &&
          cached.isNotEmpty) {
        setState(() {
          _tasks = cached;
          _selectedTask = _activeTaskId != null
              ? _firstWhereOrNull(cached, (t) => t.id == _activeTaskId)
              : _firstWhereOrNull(cached, (t) => t.canTrack);
        });
      }
      final tasks = await widget.api.myTasks(projectId: projectId);
      if (!mounted || projectId != _selectedProjectId) return;
      await widget.identity.saveCatalog(
        "tasks:$projectId",
        tasks.map((t) => t.toJson()).toList(),
      );
      if (!mounted || projectId != _selectedProjectId) return;

      setState(() {
        _tasks = tasks;
        // Сохраняем выбор, если задача осталась в списке.
        final keep = _selectedTask == null
            ? null
            : _firstWhereOrNull(tasks, (t) => t.id == _selectedTask!.id);
        _selectedTask = _activeTaskId != null
            ? _firstWhereOrNull(tasks, (t) => t.id == _activeTaskId)
            : keep ??
                  _firstWhereOrNull(
                    tasks,
                    (t) =>
                        t.canTrack &&
                        t.status != "Done" &&
                        t.status != "Cancelled",
                  );
      });
    } catch (_) {
      // нет связи — оставляем то, что уже есть
    }
  }

  Future<void> _record(WorkEventType type) async {
    if (_busy) return;
    final task = _selectedTask;

    if (task == null) {
      _show(
        'Сначала выберите задачу: время учитывается по задаче',
        isError: true,
      );
      return;
    }

    if (!task.canTrack) {
      _show(
        'Эту задачу нельзя учитывать — она назначена другому сотруднику',
        isError: true,
      );
      return;
    }

    if (_active && task.id != _activeTaskId) {
      _show("Выберите активную задачу", isError: true);
      return;
    }
    setState(() => _busy = true);
    try {
      final userId = widget.identity.userId();
      if (userId == null) return;

      await widget.store.record(
        userId: userId,
        deviceId: widget.identity.deviceId(),
        type: type,
        projectId: task.projectId,
        taskId: task.id,
      );

      await _refresh();
      // Статус задачи на сервере: руководитель должен видеть «в работе»
      // и «на паузе» сразу. Офлайн-ошибка не критична.
      try {
        await widget.api.updateTaskStatus(task.id, _statusForEvent(type));
      } catch (_) {
        // уйдёт при следующем действии, когда связь появится
      }

      // Отправка сразу: если связи нет, запись останется в Pending и
      // уйдёт при следующей синхронизации.
      final outcome = await widget.sync.syncNow();
      _online = outcome.ok;
      await _refresh();
      await _loadTasks();

      _show(
        '${type.label}: записано. ${outcome.ok ? outcome.summary : 'в очереди — ${outcome.error}'}',
        isError: !outcome.ok,
      );
    } catch (e) {
      _show('Не удалось записать событие: $e', isError: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _sync() async {
    setState(() => _busy = true);
    try {
      final outcome = await widget.sync.syncNow();
      _online = outcome.ok;
      await _refresh();
      await _loadTasks();
      _show(outcome.summary, isError: !outcome.ok);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// Ручная корректировка времени записи (FR7).
  ///
  /// Клиент не пытается сам решать, разрешена ли правка: сервер
  /// проверяет окно через PeriodEditGuard и возвращает 400 с текстом,
  /// который мы и показываем.
  Future<void> _editEvent(WorkEvent event) async {
    final picked = await showDatePicker(
      context: context,
      initialDate: event.timestamp.toLocal(),
      firstDate: DateTime(2020),
      lastDate: DateTime.now().add(const Duration(days: 1)),
    );
    if (!mounted || picked == null) return;

    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(event.timestamp.toLocal()),
    );
    if (!mounted || time == null) return;

    final newTimestamp = DateTime(
      picked.year,
      picked.month,
      picked.day,
      time.hour,
      time.minute,
    );

    setState(() => _busy = true);
    try {
      await widget.api.putWorkEvent(event, newTimestamp: newTimestamp);
      await widget.sync.syncNow();
      await _refresh();
      _show('Время обновлено');
    } on ApiException catch (e) {
      // 400 от PeriodEditGuard: правка за пределами окна 7 дней.
      _show(e.message, isError: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _deleteEvent(WorkEvent event) async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Удалить запись?'),
        content: Text(
          '${event.type.label}\n'
          '${_fmt(event.timestamp)}',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(ctx, false),
            child: const Text('Отмена'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(ctx, true),
            child: const Text('Удалить'),
          ),
        ],
      ),
    );
    if (confirmed != true || !mounted) return;

    setState(() => _busy = true);
    try {
      await widget.api.deleteWorkEvent(event.id);
      await widget.store.delete(event.id);
      await _refresh();
      _show('Запись удалена');
    } on ApiException catch (e) {
      _show(e.message, isError: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// Подзадачи задачи: список проделанной работы и форма добавления новой.
  Future<void> _openSubtasks() async {
    final task = _selectedTask;

    if (task == null) {
      _show('Сначала выберите задачу', isError: true);
      return;
    }

    await showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      builder: (ctx) => _SubtasksSheet(
        api: widget.api,
        task: task,
        onChanged: () async {
          await _loadTasks();
          await _refresh();
        },
      ),
    );
  }

  void _show(String text, {bool isError = false}) {
    if (!mounted) return;
    setState(() {
      _message = text;
      _messageIsError = isError;
    });
  }

  static String _fmt(DateTime dt) {
    final l = dt.toLocal();
    String two(int v) => v.toString().padLeft(2, '0');
    return '${two(l.day)}.${two(l.month)}.${l.year} '
        '${two(l.hour)}:${two(l.minute)}';
  }

  static String _minutes(int m) =>
      m >= 60 ? '${m ~/ 60} ч ${m % 60} мин' : '$m мин';

  /// Статус задачи на сервере, соответствующий событию таймера.
  static String _statusForEvent(WorkEventType type) => switch (type) {
    WorkEventType.startWork => 'InProgress',
    WorkEventType.endBreak => 'InProgress',
    WorkEventType.startBreak => 'Paused',
    WorkEventType.endWork => 'Done',
  };

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('WorkTime'),
        actions: [
          IconButton(
            tooltip: 'Отчёты и управление',
            icon: const Icon(Icons.dashboard_outlined),
            onPressed: _busy
                ? null
                : () async {
                    final userId = widget.identity.userId();
                    if (userId == null) return;
                    await Navigator.push(
                      context,
                      MaterialPageRoute<void>(
                        builder: (_) => WorkspaceScreen(
                          api: widget.api,
                          userId: userId,
                          role: widget.identity.role(),
                        ),
                      ),
                    );
                    if (mounted) {
                      await _loadProjects();
                      await _sync();
                    }
                  },
          ),
          IconButton(
            tooltip: 'Выйти',
            icon: const Icon(Icons.logout),
            onPressed: _busy ? null : widget.onLogout,
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: () async {
          await _sync();
        },
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            _statusCard(),
            const SizedBox(height: 12),
            _summaryRow(),
            const SizedBox(height: 16),
            _taskPicker(),
            const SizedBox(height: 12),
            _actionButtons(),
            const SizedBox(height: 8),
            OutlinedButton.icon(
              icon: const Icon(Icons.list_alt),
              label: const Text('Подзадачи и проделанная работа'),
              onPressed: _selectedTask == null || _busy ? null : _openSubtasks,
            ),
            const SizedBox(height: 16),
            _syncBanner(),
            if (_message != null) ...[
              const SizedBox(height: 12),
              Container(
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(
                  color: _messageIsError
                      ? Colors.red.withValues(alpha: 0.08)
                      : Colors.green.withValues(alpha: 0.08),
                  borderRadius: BorderRadius.circular(8),
                ),
                child: Text(
                  _message!,
                  style: TextStyle(
                    color: _messageIsError ? Colors.red : Colors.green,
                  ),
                ),
              ),
            ],
            const SizedBox(height: 20),
            Text(
              'Последние записи',
              style: Theme.of(context).textTheme.titleMedium,
            ),
            const SizedBox(height: 8),
            if (_events.isEmpty)
              const Padding(
                padding: EdgeInsets.symmetric(vertical: 24),
                child: Center(child: Text('Записей пока нет')),
              )
            else
              ..._events.map(
                (e) => Card(
                  child: ListTile(
                    leading: Icon(_iconFor(e.type)),
                    title: Text(e.type.label),
                    subtitle: Text(
                      '${_fmt(e.timestamp)}${_taskLabel(e.taskId)}',
                    ),
                    trailing: Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        _statusDot(e),
                        if (_canEdit)
                          PopupMenuButton<String>(
                            onSelected: (v) =>
                                v == 'edit' ? _editEvent(e) : _deleteEvent(e),
                            itemBuilder: (ctx) => const [
                              PopupMenuItem(
                                value: 'edit',
                                child: Text('Изменить время'),
                              ),
                              PopupMenuItem(
                                value: 'delete',
                                child: Text('Удалить'),
                              ),
                            ],
                          ),
                      ],
                    ),
                  ),
                ),
              ),
          ],
        ),
      ),
    );
  }

  /// Название задачи для строки истории (если она есть в загруженном списке).
  String _taskLabel(String? taskId) {
    if (taskId == null) return '';
    final known = _firstWhereOrNull(_tasks, (t) => t.id == taskId);
    return known == null ? '' : ' · ${known.title}';
  }

  Widget _statusCard() {
    final task = _selectedTask;
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            Icon(
              _state.icon,
              size: 40,
              color: Theme.of(context).colorScheme.primary,
            ),
            const SizedBox(width: 16),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    _state.label,
                    style: Theme.of(context).textTheme.titleLarge,
                  ),
                  Text(
                    task == null
                        ? 'Задача не выбрана'
                        : '${task.title} · ${task.projectName ?? ''}',
                  ),
                  if (_timerStart != null)
                    Text(
                      _elapsed,
                      style: Theme.of(context).textTheme.headlineSmall,
                    ),
                  Text(
                    'Сегодня: ${_summary.workLabel}, перерыв ${_summary.breakLabel}',
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  String get _elapsed {
    final elapsed = DateTime.now().difference(_timerStart!);
    String pad(int value) => value.toString().padLeft(2, "0");
    return "${pad(elapsed.inHours)}:${pad(elapsed.inMinutes % 60)}:${pad(elapsed.inSeconds % 60)}";
  }

  Widget _summaryRow() {
    return Row(
      children: [
        _tile('Отработано', _summary.workLabel),
        const SizedBox(width: 8),
        _tile('До 8 часов', _summary.remainingLabel),
        const SizedBox(width: 8),
        _tile('Дней', '${_summary.days}'),
      ],
    );
  }

  Widget _tile(String label, String value) {
    return Expanded(
      child: Card(
        child: Padding(
          padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 8),
          child: Column(
            children: [
              Text(value, style: const TextStyle(fontWeight: FontWeight.bold)),
              const SizedBox(height: 4),
              Text(
                label,
                textAlign: TextAlign.center,
                style: const TextStyle(fontSize: 12),
              ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _taskPicker() {
    final task = _selectedTask;

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        DropdownButtonFormField<String>(
          key: ValueKey(_selectedProjectId),
          isExpanded: true,
          initialValue: _projects.any((p) => p.id == _selectedProjectId)
              ? _selectedProjectId
              : null,
          decoration: const InputDecoration(
            labelText: 'Проект',
            border: OutlineInputBorder(),
          ),
          items: _projects
              .map(
                (pr) => DropdownMenuItem<String>(
                  value: pr.id,
                  child: Text(
                    pr.myRole == 'Member'
                        ? pr.name
                        : '${pr.name} (ответственный)',
                    overflow: TextOverflow.ellipsis,
                  ),
                ),
              )
              .toList(),
          onChanged: _projects.isEmpty || _active || _busy
              ? null
              : (v) {
                  setState(() {
                    _selectedProjectId = v;
                    _selectedTask = null;
                    _tasks = [];
                  });
                  _loadTasks();
                },
        ),
        const SizedBox(height: 8),
        DropdownButtonFormField<String>(
          key: ValueKey(task?.id),
          isExpanded: true,
          initialValue: _tasks.any((t) => t.id == task?.id) ? task?.id : null,
          decoration: InputDecoration(
            labelText: 'Задача',
            border: const OutlineInputBorder(),
            helperText: _tasks.isEmpty
                ? 'В этом проекте нет доступных задач'
                : (task == null
                      ? 'Выберите задачу — время учитывается по ней'
                      : 'таймер ${_minutes(task.trackedMinutes)} · подзадачи '
                            '${_minutes(task.subtaskMinutes)} · до '
                            '${_fmt(task.dueDate)}'),
          ),
          items: _tasks
              .map(
                (t) => DropdownMenuItem<String>(
                  value: t.id,
                  child: Text(
                    t.canTrack ? t.title : '${t.title} (только просмотр)',
                    overflow: TextOverflow.ellipsis,
                  ),
                ),
              )
              .toList(),
          onChanged: _tasks.isEmpty || _active || _busy
              ? null
              : (v) {
                  setState(() {
                    _selectedTask = _firstWhereOrNull(_tasks, (t) => t.id == v);
                  });
                },
        ),
      ],
    );
  }

  Widget _actionButtons() {
    final task = _selectedTask;
    final enabled = !_busy && task != null && task.canTrack;

    return Column(
      children: [
        if (_state == _DayState.working) ...[
          FilledButton.icon(
            icon: const Icon(Icons.pause),
            label: const Text('Поставить задачу на паузу'),
            onPressed: enabled ? () => _record(WorkEventType.startBreak) : null,
          ),
          const SizedBox(height: 8),
          FilledButton.tonalIcon(
            icon: const Icon(Icons.flag),
            label: const Text('Завершить задачу'),
            onPressed: enabled ? () => _record(WorkEventType.endWork) : null,
          ),
        ] else if (_state == _DayState.onBreak) ...[
          FilledButton.icon(
            icon: const Icon(Icons.play_arrow),
            label: const Text('Продолжить задачу'),
            onPressed: enabled ? () => _record(WorkEventType.endBreak) : null,
          ),
          const SizedBox(height: 8),
          FilledButton.tonalIcon(
            icon: const Icon(Icons.flag),
            label: const Text('Завершить задачу'),
            onPressed: enabled ? () => _record(WorkEventType.endWork) : null,
          ),
        ] else ...[
          FilledButton.icon(
            icon: const Icon(Icons.play_arrow),
            label: const Text('Начать задачу'),
            onPressed:
                enabled && task.status != "Done" && task.status != "Cancelled"
                ? () => _record(WorkEventType.startWork)
                : null,
          ),
        ],
      ],
    );
  }

  Widget _syncBanner() {
    return Card(
      color: _pending > 0
          ? Colors.orange.withValues(alpha: 0.12)
          : Colors.green.withValues(alpha: 0.08),
      child: ListTile(
        leading: Icon(
          _pending > 0
              ? Icons.cloud_upload_outlined
              : Icons.cloud_done_outlined,
          color: _pending > 0 ? Colors.orange : Colors.green,
        ),
        title: Text(
          _pending > 0
              ? 'Ждут отправки: $_pending'
              : _online
              ? 'Все данные синхронизированы'
              : 'Нет связи с сервером',
        ),
        subtitle: const Text('Тяните вниз, чтобы отправить'),
        trailing: IconButton(
          icon: const Icon(Icons.sync),
          onPressed: _busy ? null : _sync,
        ),
      ),
    );
  }

  Widget _statusDot(WorkEvent e) {
    final synced = e.syncStatus == SyncStatus.synced;
    return Padding(
      padding: const EdgeInsets.only(right: 4),
      child: Icon(
        synced ? Icons.cloud_done : Icons.cloud_upload,
        size: 18,
        color: synced ? Colors.green : Colors.orange,
      ),
    );
  }

  IconData _iconFor(WorkEventType type) => switch (type) {
    WorkEventType.startWork => Icons.play_arrow,
    WorkEventType.endWork => Icons.stop,
    WorkEventType.startBreak => Icons.pause,
    WorkEventType.endBreak => Icons.play_circle_outline,
  };
}

/// Первый элемент, удовлетворяющий условию, или `null`.
///
/// Собственный хелпер вместо `package:collection`, чтобы не тянуть
/// дополнительный импорт ради одной операции.
T? _firstWhereOrNull<T>(Iterable<T> items, bool Function(T) test) {
  for (final item in items) {
    if (test(item)) return item;
  }
  return null;
}

/// Нижняя панель подзадач: список проделанной работы и форма добавления.
///
/// Подзадачи хранятся только на сервере (в локальную очередь не входят),
/// поэтому добавление требует связи — при офлайне показывается сообщение.
class _SubtasksSheet extends StatefulWidget {
  final ApiClient api;
  final TaskInfo task;
  final Future<void> Function() onChanged;

  const _SubtasksSheet({
    required this.api,
    required this.task,
    required this.onChanged,
  });

  @override
  State<_SubtasksSheet> createState() => _SubtasksSheetState();
}

class _SubtasksSheetState extends State<_SubtasksSheet> {
  final _titleController = TextEditingController();
  final _descriptionController = TextEditingController();
  final _minutesController = TextEditingController(text: '30');

  List<SubtaskInfo> _subtasks = [];
  bool _busy = false;
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _titleController.dispose();
    _descriptionController.dispose();
    _minutesController.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    setState(() => _loading = true);
    try {
      final subtasks = await widget.api.subtasks(widget.task.id);
      if (!mounted) return;
      setState(() {
        _subtasks = subtasks;
        _loading = false;
        _error = null;
      });
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _loading = false;
        _error = e.toString();
      });
    }
  }

  Future<void> _add() async {
    final title = _titleController.text.trim();
    final minutes = int.tryParse(_minutesController.text.trim());

    if (title.isEmpty) {
      setState(() => _error = 'Укажите, что сделано');
      return;
    }

    if (minutes == null || minutes < 0) {
      setState(() => _error = 'Время указывается целым числом минут');
      return;
    }

    setState(() {
      _busy = true;
      _error = null;
    });

    try {
      await widget.api.addSubtask(
        widget.task.id,
        title: title,
        description: _descriptionController.text.trim().isEmpty
            ? null
            : _descriptionController.text.trim(),
        minutesSpent: minutes,
      );

      _titleController.clear();
      _descriptionController.clear();
      _minutesController.text = '30';

      await _load();
      await widget.onChanged();
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final task = widget.task;

    return Padding(
      padding: EdgeInsets.only(
        left: 16,
        right: 16,
        top: 16,
        bottom: MediaQuery.of(context).viewInsets.bottom + 16,
      ),
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(task.title, style: Theme.of(context).textTheme.titleLarge),
            Text(
              '${task.projectName ?? ''} · срок до '
              '${task.dueDate.day.toString().padLeft(2, '0')}.'
              '${task.dueDate.month.toString().padLeft(2, '0')}.'
              '${task.dueDate.year}',
            ),
            const SizedBox(height: 12),
            if (_loading)
              const Center(
                child: Padding(
                  padding: EdgeInsets.all(16),
                  child: CircularProgressIndicator(),
                ),
              )
            else if (_subtasks.isEmpty)
              const Padding(
                padding: EdgeInsets.symmetric(vertical: 12),
                child: Text('Подзадач пока нет — добавьте первую'),
              )
            else
              ..._subtasks.map(
                (s) => Card(
                  margin: const EdgeInsets.only(bottom: 8),
                  child: ListTile(
                    dense: true,
                    leading: Icon(
                      s.isCompleted
                          ? Icons.check_circle
                          : Icons.radio_button_unchecked,
                      color: s.isCompleted ? Colors.green : Colors.grey,
                    ),
                    title: Text(s.title),
                    subtitle: Text(
                      [
                        if (s.description != null && s.description!.isNotEmpty)
                          s.description!,
                        '${s.minutesSpent} мин',
                      ].join(' · '),
                    ),
                  ),
                ),
              ),
            const SizedBox(height: 12),
            Text(
              'Новая подзадача',
              style: Theme.of(context).textTheme.titleMedium,
            ),
            const SizedBox(height: 8),
            TextField(
              controller: _titleController,
              decoration: const InputDecoration(
                labelText: 'Что сделано',
                border: OutlineInputBorder(),
              ),
            ),
            const SizedBox(height: 8),
            TextField(
              controller: _descriptionController,
              maxLines: 3,
              decoration: const InputDecoration(
                labelText: 'Описание результата',
                border: OutlineInputBorder(),
              ),
            ),
            const SizedBox(height: 8),
            TextField(
              controller: _minutesController,
              keyboardType: TextInputType.number,
              decoration: const InputDecoration(
                labelText: 'Затрачено минут',
                border: OutlineInputBorder(),
              ),
            ),
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(_error!, style: const TextStyle(color: Colors.red)),
            ],
            const SizedBox(height: 12),
            FilledButton.icon(
              icon: const Icon(Icons.add),
              label: const Text('Добавить подзадачу'),
              onPressed: _busy ? null : _add,
            ),
          ],
        ),
      ),
    );
  }
}
