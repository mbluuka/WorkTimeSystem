import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:path_provider/path_provider.dart';
import 'package:crypto/crypto.dart';

/// Local origin for the shared WebReact interface. The remote server is the
/// single source of static files. Only static responses are persisted.
class SharedWebHost {
  final HttpServer _listener;
  final Uri server;
  final Directory _cache;
  final HttpClient _client = HttpClient()
    ..connectionTimeout = const Duration(seconds: 15);
  Uri get origin => Uri.parse('http://127.0.0.1:${_listener.port}/');

  SharedWebHost._(this._listener, this.server, this._cache) {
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
  }) async {
    final server = normalize(address);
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
      return SharedWebHost._(listener, server, cache);
    }
    throw StateError('Не удалось выделить локальный адрес WorkTime.');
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
        if (await cached()) return;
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
        if (!api && await cached()) return;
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
