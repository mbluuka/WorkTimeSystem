// ignore_for_file: deprecated_member_use
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:work_time_mobile/screens/workspace_screen.dart';
import 'package:work_time_mobile/services/api_client.dart';
import 'package:work_time_mobile/services/device_identity.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  test('Учётные записи получают разные идентификаторы устройства', () async {
    SharedPreferences.setMockInitialValues({
      'worktime_device_id': 'legacy-device',
    });
    final identity = DeviceIdentity();
    await identity.init();
    await identity.saveSession('token', 'employee', 'employee@example.com');
    final employeeDevice = identity.deviceId();
    expect(employeeDevice, 'legacy-device');
    await identity.clearSession();
    await identity.saveSession('token', 'admin', 'admin@example.com', 'Admin');
    final adminDevice = identity.deviceId();
    expect(adminDevice, isNot(employeeDevice));
    await identity.clearSession();
    await identity.saveSession('token', 'employee', 'employee@example.com');
    expect(identity.deviceId(), employeeDevice);
  });

  test('Экспорт сохраняет бинарные данные и передаёт токен', () async {
    final api = ApiClient(
      'http://localhost:8080',
      client: MockClient((request) async {
        expect(request.method, 'POST');
        expect(request.url.path, '/api/reports/export/pdf');
        expect(request.headers['Authorization'], 'Bearer token');
        return http.Response.bytes([37, 80, 68, 70], 200);
      }),
    )..setToken('token');
    final result = await api.download(
      '/api/reports/export/pdf',
      body: {'userIds': []},
    );
    expect(result, [37, 80, 68, 70]);
  });

  testWidgets('Сотрудник видит личные разделы, директор — административные', (
    tester,
  ) async {
    final api = ApiClient('http://localhost:8080');
    await tester.pumpWidget(
      MaterialApp(
        home: WorkspaceScreen(api: api, userId: 'employee', role: 'Employee'),
      ),
    );
    expect(find.text('Мои отчёты'), findsOneWidget);
    expect(find.text('Отчёты команды'), findsNothing);
    expect(find.text('Журнал аудита'), findsNothing);
    await tester.pumpWidget(
      MaterialApp(
        home: WorkspaceScreen(api: api, userId: 'director', role: 'Director'),
      ),
    );
    expect(find.text('Отчёты команды'), findsOneWidget);
    expect(find.text('Журнал аудита'), findsOneWidget);
  });
}
