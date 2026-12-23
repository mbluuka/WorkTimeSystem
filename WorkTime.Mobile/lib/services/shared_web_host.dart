import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:path_provider/path_provider.dart';
import 'package:crypto/crypto.dart';

typedef WebAssetLoader = Future<Uint8List?> Function(String path);

/// Local origin for the shared WebReact interface. A bundled build supplies
/// the UI when the configured server has an older build or is offline.
class SharedWebHost {
  final HttpServer _listener;
  final Uri server;
  final Directory _cache;
  final WebAssetLoader? _loadBundledAsset;
  final bool _preferBundled;
  final HttpClient _client = HttpClient()
    ..connectionTimeout = const Duration(seconds: 15);
  Uri get origin => Uri.parse('http://127.0.0.1:${_listener.port}/');

  SharedWebHost._(
    this._listener,
    this.server,
    this._cache,
    this._loadBundledAsset,
    this._preferBundled,
  ) {
    _listener.listen((request) => unawaited(_handle(request)));
  }

  static Uri normalize(String value) {
    value = value.trim();
    if (!value.contains('://')) value = 'http://$value';
    final uri = Uri.tryParse(value);
    if (uri == null ||
        !['http', 'https'].contains(uri.scheme) ||
        uri.host.isEmpty ||
        uri.userInfo.isNotEmpty ||
        (uri.path.isNotEmpty && uri.path != '/') ||
        uri.hasQuery ||
        uri.hasFragment) {
      throw const FormatException(
        'Укажите адрес сервера, например http://10.0.2.2:8080.',
      );
    }
    return uri.replace(path: '/');
  }

  static Future<SharedWebHost> start(
    String address, {
    Directory? cacheRoot,
    WebAssetLoader? loadBundledAsset,
  }) async {
    final server = normalize(address);
    final bundledIndex = await loadBundledAsset?.call("index.html");
    final bundledRevision = _uiRevision(bundledIndex);
    final preferBundled =
        bundledRevision > 0 && await _serverRevision(server) < bundledRevision;
    final key = _hash(server.toString());
    final directory = cacheRoot ?? await getApplicationSupportDirectory();
    final root = Directory('${directory.path}/web-cache');
    final cache = Directory('${root.path}/$key');
    await cache.create(recursive: true);
    final initial = int.parse(key.substring(0, 4), radix: 16) % 10000;
    // Reserve origins by server so changing servers cannot reuse another
    // server's browser session or outbox even when two hashes share a port.
    for (var offset = 0; offset < 10000; offset++) {
      final port = 42000 + (initial + offset) % 10000;
      final owner = File('${root.path}/port-$port');
      try {
        await owner.create(exclusive: true);
        await owner.writeAsString(key);
      } on FileSystemException {
        if (!await owner.exists()) rethrow;
      }
      if (await owner.readAsString() != key) continue;
      final listener = await HttpServer.bind(
        InternetAddress.loopbackIPv4,
        port,
      );
      return SharedWebHost._(
        listener,
        server,
        cache,
        loadBundledAsset,
        preferBundled,
      );
    }
    throw StateError('Не удалось выделить локальный адрес WorkTime.');
  }

  static int _uiRevision(Uint8List? bytes) {
    if (bytes == null) return 0;
    final html = utf8.decode(bytes, allowMalformed: true);
    final match = RegExp(r'name="worktime-ui-revision"\s+content="(\d+)"')
        .firstMatch(html);
    return int.tryParse(match?.group(1) ?? '') ?? 0;
  }

  static Future<int> _serverRevision(Uri server) async {
    final client = HttpClient()..connectionTimeout = const Duration(seconds: 5);
    try {
      final request = await client
          .getUrl(server.resolve('/index.html'))
          .timeout(const Duration(seconds: 5));
      request.followRedirects = false;
      final response = await request.close().timeout(
        const Duration(seconds: 5),
      );
      if (response.statusCode != 200) return 0;
      final bytes = BytesBuilder(copy: false);
      await for (final chunk in response.timeout(const Duration(seconds: 5))) {
        bytes.add(chunk);
      }
      return _uiRevision(bytes.takeBytes());
    } catch (_) {
      return 0;
    } finally {
      client.close(force: true);
    }
  }

  Future<bool> _serveBundled(HttpRequest request) async {
    final loader = _loadBundledAsset;
    if (loader == null) return false;
    final path = request.uri.path == '/'
        ? 'index.html'
        : request.uri.path.substring(1);
    final bytes = await loader(path);
    if (bytes == null) return false;

    final contentType = switch (path.split('.').last) {
      'html' => 'text/html; charset=utf-8',
      'js' => 'application/javascript; charset=utf-8',
      'css' => 'text/css; charset=utf-8',
      'svg' => 'image/svg+xml',
      'webmanifest' => 'application/manifest+json',
      _ => 'application/octet-stream',
    };
    request.response.headers.set(HttpHeaders.contentTypeHeader, contentType);
    request.response.headers.set(HttpHeaders.cacheControlHeader, 'no-cache');
    if (request.method != 'HEAD') request.response.add(bytes);
    return true;
  }

  static String _hash(String value) =>
      sha256.convert(utf8.encode(value)).toString();

  bool _staticPath(String path) =>
      [
        '/',
        '/index.html',
        '/service-worker.js',
        '/manifest.webmanifest',
      ].contains(path) ||
      path.startsWith('/assets/') ||
      path.startsWith('/icons/');

  Future<void> _handle(HttpRequest request) async {
    final response = request.response;
    final path = request.uri.path;
    final api = path.toLowerCase().startsWith('/api/');
    final readOnly = ['GET', 'HEAD'].contains(request.method);
    final requestOrigin = request.headers.value('origin');
    final key = _hash(request.uri.toString());
    final file = File('${_cache.path}/$key');
    final typeFile = File('${file.path}.type');

    Future<bool> cached() async {
      if (!await file.exists() || !await typeFile.exists()) return false;
      response.headers.set(
        HttpHeaders.contentTypeHeader,
        await typeFile.readAsString(),
      );
      response.headers.set(HttpHeaders.cacheControlHeader, 'no-cache');
      if (request.method != 'HEAD') await response.addStream(file.openRead());
      return true;
    }

    try {
      if ((requestOrigin != null && requestOrigin != origin.origin) ||
          request.headers.host != '127.0.0.1' ||
          (!api && !readOnly)) {
        response.statusCode = 403;
        return;
      }
      if (!api && !_staticPath(path)) {
        response.statusCode = 404;
        return;
      }
      if (!api && _preferBundled && await _serveBundled(request)) return;
      final target = server.resolve(request.uri.toString());
      if (target.origin != server.origin) {
        response.statusCode = 403;
        return;
      }
      final outgoing = await _client
          .openUrl(request.method, target)
          .timeout(const Duration(seconds: 15));
      outgoing.followRedirects = false;
      if (api) {
        for (final name in [
          'authorization',
          'content-type',
          'idempotency-key',
        ]) {
          final value = request.headers.value(name);
          if (value != null) outgoing.headers.set(name, value);
        }
        if (!readOnly) await outgoing.addStream(request);
      }
      final upstream = await outgoing.close().timeout(
        const Duration(seconds: 15),
      );
      final contentType =
          upstream.headers.value(HttpHeaders.contentTypeHeader) ??
          'application/octet-stream';
      if (!api && upstream.statusCode == 200 && request.method == 'GET') {
        final builder = BytesBuilder(copy: false);
        await for (final chunk in upstream.timeout(
          const Duration(seconds: 15),
        )) {
          builder.add(chunk);
        }
        final bytes = builder.takeBytes();
        await file.writeAsBytes(bytes, flush: true);
        await typeFile.writeAsString(contentType);
        response.headers.set(HttpHeaders.contentTypeHeader, contentType);
        response.headers.set(HttpHeaders.cacheControlHeader, 'no-cache');
        response.add(bytes);
        return;
      }
      if (!api && upstream.statusCode >= 500) {
        await upstream.drain<void>();
        if (await cached() || await _serveBundled(request)) return;
        response.statusCode = 503;
        return;
      }
      response.statusCode = upstream.statusCode;
      response.headers.set(HttpHeaders.contentTypeHeader, contentType);
      final disposition = upstream.headers.value('content-disposition');
      if (disposition != null) {
        response.headers.set('content-disposition', disposition);
      }
      if (api) response.headers.set(HttpHeaders.cacheControlHeader, 'no-store');
      await response.addStream(upstream);
    } catch (_) {
      try {
        if (!api && (await cached() || await _serveBundled(request))) return;
        response.statusCode = 503;
        response.headers.contentType = api
            ? ContentType.json
            : ContentType.html;
        response.write(
          api ? '{"message":"Сервер WorkTime недоступен"}' : '<meta charset=utf-8><h2>Сервер WorkTime недоступен</h2><p>Проверьте адрес и обновите страницу.</p>',
        );
      } catch (_) {
        // The WebView may have cancelled the request.
      }
    } finally {
      await response.close();
    }
  }

  Future<void> close() async {
    _client.close(force: true);
    await _listener.close(force: true);
  }
}
