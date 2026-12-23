import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:work_time_mobile/services/shared_web_host.dart';

void main() {
  test(
    'Общий WebReact: прокси API и статические файлы при отключении сервера',
    () async {
      final directory = await Directory.systemTemp.createTemp(
        'worktime-host-test-',
      );
      final upstream = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
      upstream.listen((request) async {
        if (request.uri.path == '/') {
          request.response.headers.contentType = ContentType.html;
          request.response.write('<html>WorkTime</html>');
        } else if (request.uri.path == '/api/auth/login') {
          final body = await utf8.decoder.bind(request).join();
          request.response.headers.contentType = ContentType.json;
          request.response.write(
            jsonEncode({'token': jsonDecode(body)['email']}),
          );
        } else if (request.uri.path == '/api/reports/export/xlsx') {
          expect(request.headers.value('authorization'), 'Bearer demo');
          request.response.headers.contentType = ContentType.binary;
          request.response.add([80, 75, 3, 4]);
        } else {
          request.response.statusCode = 404;
        }
        await request.response.close();
      });
      final address = 'http://127.0.0.1:${upstream.port}';
      final host = await SharedWebHost.start(address, cacheRoot: directory);
      final client = HttpClient();
      addTearDown(() async {
        client.close(force: true);
        await host.close();
        await upstream.close(force: true);
        await directory.delete(recursive: true);
      });

      final html = await (await client.getUrl(host.origin)).close();
      expect(html.statusCode, 200);
      expect(await utf8.decoder.bind(html).join(), contains('WorkTime'));

      final login = await client.postUrl(
        host.origin.resolve('/api/auth/login'),
      );
      login.headers.contentType = ContentType.json;
      login.write('{"email":"demo"}');
      expect(jsonDecode(await utf8.decoder.bind(await login.close()).join()), {
        'token': 'demo',
      });

      final file = await client.getUrl(
        host.origin.resolve('/api/reports/export/xlsx'),
      );
      file.headers.set('authorization', 'Bearer demo');
      final bytes = await (await file.close()).fold<List<int>>(
        [],
        (all, chunk) => all..addAll(chunk),
      );
      expect(bytes, [80, 75, 3, 4]);

      final crossOrigin = await client.getUrl(host.origin);
      crossOrigin.headers.set('origin', 'https://unrelated.test');
      final rejected = await crossOrigin.close();
      expect(rejected.statusCode, 403);
      await rejected.drain<void>();

      await upstream.close(force: true);
      final offline = await (await client.getUrl(host.origin)).close();
      expect(await utf8.decoder.bind(offline).join(), contains('WorkTime'));
      final unavailable = await (await client.getUrl(
        host.origin.resolve('/api/reports/export/xlsx'),
      )).close();
      expect(unavailable.statusCode, 503);
      await unavailable.drain<void>();
    },
  );

  for (final remoteRevision in [1, 3]) {
    test('Выбор версии WebReact: сервер $remoteRevision', () async {
      final directory = await Directory.systemTemp.createTemp(
        'worktime-bundle-test-',
      );
      final upstream = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
      upstream.listen((request) async {
        if (request.uri.path.startsWith('/api/')) {
          request.response.write('server-api');
        } else {
          request.response.write(
            '<meta name="worktime-ui-revision" content="$remoteRevision">remote-ui',
          );
        }
        await request.response.close();
      });
      final host = await SharedWebHost.start(
        'http://127.0.0.1:${upstream.port}',
        cacheRoot: directory,
        loadBundledAsset: (path) async => path == 'index.html'
            ? Uint8List.fromList(
                utf8.encode(
                  '<meta name="worktime-ui-revision" content="2">bundled-ui',
                ),
              )
            : null,
      );
      final client = HttpClient();
      addTearDown(() async {
        client.close(force: true);
        await host.close();
        await upstream.close(force: true);
        await directory.delete(recursive: true);
      });

      final html = await (await client.getUrl(host.origin)).close();
      expect(
        await utf8.decoder.bind(html).join(),
        contains(remoteRevision < 2 ? 'bundled-ui' : 'remote-ui'),
      );
      final api = await (await client.getUrl(
        host.origin.resolve('/api/health'),
      )).close();
      expect(await utf8.decoder.bind(api).join(), 'server-api');
    });
  }
}
