// ignore_for_file: deprecated_member_use
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:webview_flutter/webview_flutter.dart';

import '../services/shared_web_host.dart';

/// Both mobile and desktop render the same deployed WebReact UI. The native
/// client can still be opened to synchronize older SQLite records.
class SharedClientApp extends StatelessWidget {
  final Widget legacyClient;
  const SharedClientApp({super.key, required this.legacyClient});

  @override
  Widget build(BuildContext context) => MaterialApp(
    title: 'WorkTime',
    debugShowCheckedModeBanner: false,
    theme: ThemeData(
      colorSchemeSeed: const Color(0xff0f3460),
      useMaterial3: true,
    ),
    home: _SharedWebScreen(legacyClient: legacyClient),
  );
}

class _SharedWebScreen extends StatefulWidget {
  final Widget legacyClient;
  const _SharedWebScreen({required this.legacyClient});
  @override
  State<_SharedWebScreen> createState() => _SharedWebScreenState();
}

class _SharedWebScreenState extends State<_SharedWebScreen> {
  SharedWebHost? _host;
  WebViewController? _controller;
  String _server = 'http://10.0.2.2:8080';
  String? _error;
  bool _connecting = false;
  bool _saving = false;
  static const _files = MethodChannel('worktime/files');

  @override
  void initState() {
    super.initState();
    _initialize();
  }

  Future<void> _initialize() async {
    final preferences = await SharedPreferences.getInstance();
    _server =
        preferences.getString('worktime_web_server') ??
        preferences.getString('worktime_server_url') ??
        _server;
    await _connect();
  }

  Future<void> _connect() async {
    if (!mounted || _connecting) return;
    setState(() {
      _connecting = true;
      _error = null;
      _controller = null;
    });
    try {
      final address = SharedWebHost.normalize(_server);
      await _host?.close();
      _host = await SharedWebHost.start(
        address.toString(),
        loadBundledAsset: _loadWebAsset,
      );
      final origin = _host!.origin;
      final controller = WebViewController();
      await controller.setJavaScriptMode(JavaScriptMode.unrestricted);
      await controller.addJavaScriptChannel(
        'WorkTimeNative',
        onMessageReceived: (message) => _saveReport(message.message),
      );
      await controller.setNavigationDelegate(
        NavigationDelegate(
          onNavigationRequest: (request) {
            final uri = Uri.tryParse(request.url);
            return uri != null &&
                    (uri.scheme == "http" || uri.scheme == "https") &&
                    uri.origin == origin.origin
                ? NavigationDecision.navigate
                : NavigationDecision.prevent;
          },
          onWebResourceError: (error) {
            if (error.isForMainFrame == true && mounted) {
              setState(() => _error = error.description);
            }
          },
          onPageFinished: (_) {
            if (mounted) setState(() => _error = null);
          },
        ),
      );
      if (!mounted) {
        await _host?.close();
        return;
      }
      setState(() => _controller = controller);
      await controller.loadRequest(origin);
      final preferences = await SharedPreferences.getInstance();
      await preferences.setString('worktime_web_server', address.toString());
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      if (mounted) setState(() => _connecting = false);
    }
  }

  Future<Uint8List?> _loadWebAsset(String path) async {
    try {
      final data = await rootBundle.load("assets/web/$path");
      return data.buffer.asUint8List(data.offsetInBytes, data.lengthInBytes);
    } on FlutterError {
      return null;
    }
  }

  Future<void> _saveReport(String raw) async {
    if (_saving) return;
    _saving = true;
    try {
      final message = jsonDecode(raw) as Map<String, dynamic>;
      if (message['type'] != 'save-report') return;
      final name = (message['name'] as String).split(RegExp(r'[/\\]')).last;
      final data = Uint8List.fromList(base64Decode(message['data'] as String));
      final saved = await _files.invokeMethod<bool>('save', {
        'name': name,
        'bytes': data,
        'mime': name.endsWith('.pdf') ? 'application/pdf' : 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      });
      if (saved == true && mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(const SnackBar(content: Text('Отчёт сохранён')));
      }
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      _saving = false;
    }
  }

  Future<void> _settings() async {
    final controller = TextEditingController(text: _server);
    final address = await showDialog<String>(
      context: context,
      builder: (dialog) => AlertDialog(
        title: const Text('Адрес сервера'),
        content: TextField(
          controller: controller,
          keyboardType: TextInputType.url,
          decoration: const InputDecoration(labelText: 'http://10.0.2.2:8080'),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(dialog),
            child: const Text('Отмена'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(dialog, controller.text),
            child: const Text('Подключиться'),
          ),
        ],
      ),
    );
    controller.dispose();
    if (address != null && mounted) {
      _server = address;
      await _connect();
    }
  }

  @override
  void dispose() {
    _host?.close();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(
      toolbarHeight: 44,
      title: const Text('WorkTime'),
      actions: [
        IconButton(
          tooltip: 'Обновить',
          icon: const Icon(Icons.refresh),
          onPressed: _connecting
              ? null
              : () {
                  _connect();
                },
        ),
        PopupMenuButton<String>(
          onSelected: (value) {
            if (value == 'server') {
              _settings();
            } else {
              Navigator.push(
                context,
                MaterialPageRoute<void>(builder: (_) => widget.legacyClient),
              );
            }
          },
          itemBuilder: (_) => const [
            PopupMenuItem(value: 'server', child: Text('Адрес сервера')),
            PopupMenuItem(
              value: 'legacy',
              child: Text('Локальная очередь SQLite'),
            ),
          ],
        ),
      ],
    ),
    body: SafeArea(
      child: Column(
        children: [
          if (_connecting) const LinearProgressIndicator(),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.all(12),
              child: Text(
                _error!,
                style: TextStyle(color: Theme.of(context).colorScheme.error),
              ),
            ),
          Expanded(
            child: _controller == null
                ? Center(
                    child: FilledButton(
                      onPressed: _connecting ? null : _settings,
                      child: const Text('Настроить сервер'),
                    ),
                  )
                : WebViewWidget(controller: _controller!),
          ),
        ],
      ),
    ),
  );
}
