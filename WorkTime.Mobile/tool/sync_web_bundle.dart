import 'dart:io';

/// Copies the built shared frontend into APK assets.
/// Run after building WorkTime.WebReact.
Future<void> main() async {
  final mobile = File.fromUri(Platform.script).parent.parent;
  final source = Directory('${mobile.parent.path}/WorkTime.WebReact/dist');
  final target = Directory('${mobile.path}/assets/web');
  if (!await File('${source.path}/index.html').exists()) {
    throw StateError('Сначала соберите WorkTime.WebReact.');
  }

  final copied = <String>{};
  await for (final entity in source.list(recursive: true, followLinks: false)) {
    if (entity is! File) continue;
    final relative = entity.path.substring(source.path.length + 1);
    final destination = File('${target.path}/$relative');
    await destination.parent.create(recursive: true);
    await entity.copy(destination.path);
    copied.add(destination.path);
  }

  final generatedAssets = Directory('${target.path}/assets');
  if (await generatedAssets.exists()) {
    await for (final entity in generatedAssets.list(followLinks: false)) {
      if (entity is File && !copied.contains(entity.path)) {
        final name = entity.uri.pathSegments.last;
        if (RegExp(r'^index-[\w-]+\.(js|css)$').hasMatch(name)) {
          await entity.delete();
        }
      }
    }
  }
  stdout.writeln('WebReact: скопировано файлов ${copied.length}.');
}
